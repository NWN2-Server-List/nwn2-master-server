// xp_serverlist: an NWNX4 plugin that checks a 1.23 server in with the community's masters about once a minute, so they
// list it (MasterCheckIn.h, README.md). Skywing's master is left to xp_bugfix, which already checks in with it.

#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <mstcpip.h>
#include <windows.h>
#include <winhttp.h>

#include <cstdarg>
#include <cstdio>
#include <ctime>
#include <map>
#include <memory>
#include <share.h>
#include <string>
#include <thread>
#include <vector>

#include "MasterCheckIn.h"

#ifndef SIO_UDP_CONNRESET
#define SIO_UDP_CONNRESET _WSAIOW(IOC_VENDOR, 12)   // Winsock's IOCTL list; this SDK's mstcpip.h leaves it out
#endif

#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "winhttp.lib")

// NWNX4 calls a plugin through these virtual functions, in this order (NWNX4's plugin.h), so the order must not change.
class NwnxPlugin {
public:
    virtual ~NwnxPlugin() = default;
    virtual bool Init(char* nwnxHome) = 0;
    virtual int GetInt(char*, char*, int) { return 0; }
    virtual void SetInt(char*, char*, int, int) {}
    virtual float GetFloat(char*, char*, int) { return 0.0f; }
    virtual void SetFloat(char*, char*, int, float) {}
    virtual char* GetString(char*, char*, int) { return nullptr; }
    virtual void SetString(char*, char*, int, char*) {}
    virtual void GetFunctionClass(char* functionClass) = 0;
};

namespace {

namespace sl = serverlist;

constexpr char Version[] = "1.1";
constexpr DWORD CheckInEveryMs = 60u * 1000u;        // a master that lost the server learns of it again within a minute
constexpr DWORD ReplyWaitMs = 3000;                  // how long a round listens for the masters' answers
constexpr DWORD ListEveryMs = 60u * 60u * 1000u;     // data/masters.txt is kept by hand: read hourly
constexpr DWORD HttpTimeoutMs = 8000;                // each step of that read
constexpr std::size_t MaxListBytes = 64u * 1024u;    // data/masters.txt is a few lines
constexpr std::size_t MaxIniValue = 4096;
constexpr std::size_t MaxReplyBytes = 512;           // BMSR is 8 bytes, BMRQ 12
constexpr std::size_t FunctionClassBytes = 128;      // NWNX4's buffer (xp_bgtscc writes up to 128 there)
constexpr char FunctionClass[] = "SERVERLIST";
constexpr char Section[] = "ServerList";
// The masters when neither the ini nor git says otherwise: data/masters.txt's list as of c569c62 (Sundren's, nwn2legends',
// ours).
constexpr char DefaultMasters[] =
    "list.sundren.duckdns.org, servers.nwn2legends.com, nwn2servers.chrisvall.com, nwn2servers.bgtscc.net";
constexpr char DefaultMastersUrl[] =
    "https://raw.githubusercontent.com/NWN2-Server-List/nwn2-master-server/main/data/masters.txt";

FILE* g_log = nullptr;

void Log(const char* format, ...) {
    if (!g_log) return;
    char when[32] = {};
    const std::time_t now = std::time(nullptr);
    std::tm local{};
    localtime_s(&local, &now);
    std::strftime(when, sizeof(when), "%Y-%m-%d %H:%M:%S", &local);
    std::fprintf(g_log, "[%s] ", when);
    va_list args;
    va_start(args, format);
    std::vfprintf(g_log, format, args);
    va_end(args);
    std::fputc('\n', g_log);
    std::fflush(g_log);
}

struct Settings {
    std::string home;                   // NWNX4's folder: the ini and the log are there
    std::string ini;                    // xp_serverlist.ini there
    std::vector<sl::Master> masters;    // the ini's, used until git's list is read
    std::string iniMasters;             // the ini's Masters line as written, empty when it has none
    std::string mastersUrl;             // data/masters.txt in git; empty for the ini's list only
    uint16_t gamePort = sl::DefaultGamePort;
    sl::Report report;                  // the ini's Discord and World, sent to a master that asks (BMRQ) if either is set
};

std::string IniValue(const std::string& ini, const char* key, const char* fallback) {
    std::vector<char> value(MaxIniValue);
    GetPrivateProfileStringA(Section, key, fallback, value.data(), DWORD(value.size()), ini.c_str());
    return value.data();
}

Settings ReadSettings(const std::string& home) {
    Settings s;
    const std::string ini = home + "\\xp_serverlist.ini";
    const UINT port = GetPrivateProfileIntA(Section, "Port", 0, ini.c_str());
    s.home = home;
    s.ini = ini;
    s.masters = sl::parseMasters(IniValue(ini, "Masters", DefaultMasters));
    s.iniMasters = IniValue(ini, "Masters", "");
    s.mastersUrl = IniValue(ini, "MastersUrl", DefaultMastersUrl);
    s.gamePort = (port > 0 && port <= 65535) ? uint16_t(port) : sl::gamePort(GetCommandLineA());
    s.report = { IniValue(ini, "Discord", ""), IniValue(ini, "World", "") };
    return s;
}

std::string Names(const std::vector<sl::Master>& masters) {
    const std::string line = sl::mastersLine(masters);
    return line.empty() ? "none" : line;
}

// ---- data/masters.txt from git ----

bool ReadBody(HINTERNET request, std::string& body) {
    DWORD status = 0, size = sizeof(status);
    if (!WinHttpSendRequest(request, WINHTTP_NO_ADDITIONAL_HEADERS, 0, WINHTTP_NO_REQUEST_DATA, 0, 0, 0) ||
        !WinHttpReceiveResponse(request, nullptr))
        return false;
    WinHttpQueryHeaders(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status,
                        &size, WINHTTP_NO_HEADER_INDEX);
    if (status != 200) return false;
    for (;;) {
        char chunk[4096];
        DWORD got = 0;
        if (!WinHttpReadData(request, chunk, sizeof(chunk), &got)) return false;
        if (got == 0) return true;
        body.append(chunk, got);
        if (body.size() > MaxListBytes) return false;
    }
}

// GET an https URL: a 200 with at most MaxListBytes.
bool HttpsGet(const std::string& url, std::string& body) {
    const std::wstring wide(url.begin(), url.end());
    wchar_t host[256] = {}, path[1024] = {};
    URL_COMPONENTS parts{};
    parts.dwStructSize = sizeof(parts);
    parts.lpszHostName = host;
    parts.dwHostNameLength = DWORD(std::size(host) - 1);
    parts.lpszUrlPath = path;
    parts.dwUrlPathLength = DWORD(std::size(path) - 1);
    body.clear();
    if (!WinHttpCrackUrl(wide.c_str(), 0, 0, &parts) || parts.nScheme != INTERNET_SCHEME_HTTPS) return false;
    HINTERNET session = WinHttpOpen(L"xp_serverlist/1.1", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, WINHTTP_NO_PROXY_NAME,
                                    WINHTTP_NO_PROXY_BYPASS, 0);
    if (!session) return false;
    WinHttpSetTimeouts(session, HttpTimeoutMs, HttpTimeoutMs, HttpTimeoutMs, HttpTimeoutMs);
    HINTERNET connection = WinHttpConnect(session, host, parts.nPort, 0);
    HINTERNET request = connection ? WinHttpOpenRequest(connection, L"GET", path, nullptr, WINHTTP_NO_REFERER,
                                                        WINHTTP_DEFAULT_ACCEPT_TYPES, WINHTTP_FLAG_SECURE)
                                   : nullptr;
    const bool ok = request && ReadBody(request, body);
    if (request) WinHttpCloseHandle(request);
    if (connection) WinHttpCloseHandle(connection);
    WinHttpCloseHandle(session);
    return ok;
}

// The masters a round checks in with: git's list when it can be read (hourly), else the last one, at start the ini's.
struct MasterList {
    std::vector<sl::Master> masters;
    std::string iniLine;                // the ini's Masters line as last read or written
    std::string logged;                 // the list as last logged, so a line comes only when it changes
    DWORD readAt = 0;
    bool tried = false;
};

// Git's list into the ini's Masters line, so a start while GitHub can't be reached checks in with it.
void SaveMasters(const Settings& s, MasterList& list) {
    const std::string line = sl::mastersLine(list.masters);
    if (!WritePrivateProfileStringA(Section, "Masters", line.c_str(), s.ini.c_str())) {
        Log("masters: could not write %s (error %lu)", s.ini.c_str(), GetLastError());
        return;
    }
    list.iniLine = line;
    Log("masters: written to %s", s.ini.c_str());
}

void RefreshMasters(const Settings& s, MasterList& list) {
    const DWORD now = GetTickCount();
    if (list.tried && now - list.readAt < ListEveryMs) return;
    const char* kept = list.tried ? " (the last list: git's can't be read)" : " (the ini's list)";
    list.tried = true;
    list.readAt = now;
    std::string body;
    std::vector<sl::Master> fromGit;
    if (!s.mastersUrl.empty() && HttpsGet(s.mastersUrl, body)) fromGit = sl::parseMasters(body);
    const sl::MasterChoice choice = sl::chooseMasters(fromGit, list.masters, s.masters, list.iniLine);
    list.masters = choice.use;
    if (choice.save) SaveMasters(s, list);
    const std::string line = Names(list.masters) + (fromGit.empty() ? kept : " (git's list)");
    if (line == list.logged) return;
    list.logged = line;
    Log("masters: %s", line.c_str());
}

// ---- a round of check-ins ----

struct Target {
    std::string name;                   // host:port, as listed
    sockaddr_in to{};
    bool resolved = false;
    bool answered = false;
    bool reported = false;              // its address got the report this round
};

bool SameAddress(const sockaddr_in& a, const sockaddr_in& b) {
    return a.sin_addr.s_addr == b.sin_addr.s_addr && a.sin_port == b.sin_port;
}

// Each master's address now: names are looked up every round, since a dynamic DNS name (duckdns) moves.
std::vector<Target> Resolve(const std::vector<sl::Master>& masters) {
    std::vector<Target> out;
    for (const sl::Master& m : masters) {
        Target t;
        addrinfo hints{}, *found = nullptr;
        hints.ai_family = AF_INET;
        hints.ai_socktype = SOCK_DGRAM;
        t.name = m.host + ':' + std::to_string(m.port);
        if (getaddrinfo(m.host.c_str(), std::to_string(m.port).c_str(), &hints, &found) == 0 && found) {
            t.to = *reinterpret_cast<const sockaddr_in*>(found->ai_addr);
            t.resolved = true;
            freeaddrinfo(found);
        }
        out.push_back(t);
    }
    return out;
}

// One check-in to each address, however many names it has.
void SendCheckIns(SOCKET s, const std::vector<Target>& targets, uint16_t gamePort) {
    const sl::CheckInPacket packet = sl::checkIn(gamePort);
    for (std::size_t i = 0; i < targets.size(); ++i) {
        bool sent = !targets[i].resolved;
        for (std::size_t j = 0; j < i && !sent; ++j) sent = targets[j].resolved && SameAddress(targets[j].to, targets[i].to);
        if (sent) continue;
        sendto(s, reinterpret_cast<const char*>(packet.data()), int(packet.size()), 0,
               reinterpret_cast<const sockaddr*>(&targets[i].to), int(sizeof(sockaddr_in)));
    }
}

bool WaitReadable(SOCKET s, DWORD ms) {
    fd_set readable;
    FD_ZERO(&readable);
    FD_SET(s, &readable);
    timeval wait{ long(ms / 1000), long((ms % 1000) * 1000) };
    return select(0, &readable, nullptr, nullptr, &wait) == 1;
}

// A BMSR counts for every name of the address it came from.
void MarkAnswered(std::vector<Target>& targets, const sockaddr_in& from) {
    for (Target& t : targets) t.answered = t.answered || (t.resolved && SameAddress(t.to, from));
}

// A BMRQ gets the report only from an address this round checked in with, and once a round, so a forged one sends
// nothing elsewhere and nothing twice. Without a Discord invite or a world in the ini there is no report, as in 1.0.
void AnswerReportRequest(SOCKET s, std::vector<Target>& targets, const sockaddr_in& from, const uint8_t* data,
                         std::size_t size, const Settings& settings) {
    sl::Token token{};
    if (!sl::hasReport(settings.report) || !sl::reportRequest(data, size, token)) return;
    bool fromMaster = false, sent = false;
    for (const Target& t : targets) {
        if (!t.resolved || !SameAddress(t.to, from)) continue;
        fromMaster = true;
        sent = sent || t.reported;
    }
    if (!fromMaster || sent) return;
    const std::vector<uint8_t> packet = sl::reportPacket(token, settings.gamePort, settings.report);
    sendto(s, reinterpret_cast<const char*>(packet.data()), int(packet.size()), 0,
           reinterpret_cast<const sockaddr*>(&from), int(sizeof(from)));
    for (Target& t : targets) t.reported = t.reported || (t.resolved && SameAddress(t.to, from));
}

// The answers that come within ReplyWaitMs: BMSR, and the master's BMRQ. Its queries to the port this socket sent
// from are let go.
void ListenForAnswers(SOCKET s, std::vector<Target>& targets, const Settings& settings) {
    const DWORD until = GetTickCount() + ReplyWaitMs;
    for (DWORD now = GetTickCount(); int(until - now) > 0 && WaitReadable(s, until - now); now = GetTickCount()) {
        uint8_t reply[MaxReplyBytes];
        sockaddr_in from{};
        int fromBytes = int(sizeof(from));
        const int got = recvfrom(s, reinterpret_cast<char*>(reply), int(sizeof(reply)), 0,
                                 reinterpret_cast<sockaddr*>(&from), &fromBytes);
        if (got <= 0) continue;
        if (sl::isCheckInReply(reply, std::size_t(got)))
            MarkAnswered(targets, from);
        else
            AnswerReportRequest(s, targets, from, reply, std::size_t(got), settings);
    }
}

enum class Heard { Unknown, NoName, NoAnswer, Answers, Reported };

const char* Words(Heard h) {
    switch (h) {
    case Heard::NoName: return "name not found";
    case Heard::NoAnswer: return "no answer";
    case Heard::Answers: return "answers";
    case Heard::Reported: return "answers, report sent";
    default: return "unknown";
    }
}

Heard StateOf(const Target& t) {
    if (!t.resolved) return Heard::NoName;
    if (!t.answered) return Heard::NoAnswer;
    return t.reported ? Heard::Reported : Heard::Answers;
}

// A line for each master whose state changed since the last round; quiet otherwise.
void ReportAnswers(const std::vector<Target>& targets, std::map<std::string, Heard>& heard) {
    for (const Target& t : targets) {
        const Heard now = StateOf(t);
        Heard& before = heard[t.name];
        if (now == before) continue;
        before = now;
        Log("%s: %s", t.name.c_str(), Words(now));
    }
}

SOCKET OpenSocket() {
    const SOCKET s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (s == INVALID_SOCKET) return s;
    BOOL reportUnreachable = FALSE;     // an ICMP port unreachable must not end the next recvfrom (WSAECONNRESET)
    DWORD unused = 0;
    WSAIoctl(s, SIO_UDP_CONNRESET, &reportUnreachable, sizeof(reportUnreachable), nullptr, 0, &unused, nullptr, nullptr);
    return s;
}

void Run(const Settings s) {
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        Log("Winsock would not start: no check-ins");
        return;
    }
    const SOCKET sock = OpenSocket();
    if (sock == INVALID_SOCKET) {
        Log("no UDP socket (error %d): no check-ins", WSAGetLastError());
        return;
    }
    MasterList list;
    list.iniLine = s.iniMasters;
    std::map<std::string, Heard> heard;
    for (;;) {
        RefreshMasters(s, list);
        std::vector<Target> targets = Resolve(list.masters);
        SendCheckIns(sock, targets, s.gamePort);
        ListenForAnswers(sock, targets, s);
        ReportAnswers(targets, heard);
        Sleep(CheckInEveryMs - ReplyWaitMs);
    }
}

}

class ServerList final : public NwnxPlugin {
public:
    bool Init(char* nwnxHome) override {
        const Settings s = ReadSettings(nwnxHome ? nwnxHome : ".");
        g_log = _fsopen((s.home + "\\xp_serverlist.txt").c_str(), "w", _SH_DENYWR);
        Log("xp_serverlist %s: checks in game port %u every %u s; masters read from %s", Version, unsigned(s.gamePort),
            unsigned(CheckInEveryMs / 1000), s.mastersUrl.empty() ? "the ini only" : s.mastersUrl.c_str());
        if (sl::hasReport(s.report))
            Log("reports to each master that asks: edition 1.23, Discord \"%s\", world \"%s\"", s.report.discord.c_str(),
                s.report.world.c_str());
        std::thread(Run, s).detach();
        return true;
    }
    void GetFunctionClass(char* functionClass) override {
        strncpy_s(functionClass, FunctionClassBytes, FunctionClass, _TRUNCATE);
    }
};

namespace {
std::unique_ptr<ServerList> g_plugin;
}

extern "C" __declspec(dllexport) NwnxPlugin* GetPluginPointerV2() {
    return g_plugin.get();
}

BOOL APIENTRY DllMain(HMODULE, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) g_plugin = std::make_unique<ServerList>();
    return TRUE;
}
