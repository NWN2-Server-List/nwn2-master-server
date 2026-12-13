#pragma once
// What xp_serverlist sends a master and reads back, and the lists it reads. Header-only C++17 with no Windows, so
// tests.cpp runs it as it is.
//
// A master lists a 1.23 server once it knows the server and the server answers the master's own queries (BNXI, BNES and
// BNDS, sent from another socket). A check-in is how a master learns of it: "BMST" and the game port (a WORD,
// little-endian) to the master's UDP 6121, from any socket on the server's address. The master answers "BMSR" 0x40 0 0 0
// (docs/PROTOCOL.md; src/Nwn2MasterServer/Protocol/Messages.cs, ParseCheckIn and CheckInReply). It also sends a BMRQ
// with a token. A BMRP with that token is the server's report: NWN2ServerMod's marks it EE; xp_serverlist's states
// edition 1.23, and is sent only when the ini gives a Discord invite or a world.

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace serverlist {

inline constexpr uint16_t MasterPort = 6121;        // the masters' UDP port (README: "UDP 6121 has to be reachable")
inline constexpr uint16_t DefaultGamePort = 5121;   // nwn2server's own, when its command line has no -port
inline constexpr std::size_t MaxMasters = 16;       // a short hand-kept list (3 masters in 2026-12)
inline constexpr std::size_t MaxHostBytes = 253;    // the longest DNS name (RFC 1035)
inline constexpr std::string_view ReplyTag = "BMSR";
inline constexpr std::string_view RequestTag = "BMRQ";   // the master asks for the report (Messages.ReportRequest)
inline constexpr std::string_view ReportTag = "BMRP";
inline constexpr std::size_t TokenBytes = 8;            // Messages.TokenLength
inline constexpr std::size_t MaxStr8Bytes = 255;        // a str8 has a 1-byte length (docs/PROTOCOL.md, Replies)
inline constexpr std::string_view Edition123 = "1.23";  // the edition key's value for 1.23 (ServerReport.Edition123)

using CheckInPacket = std::array<uint8_t, 6>;
using Token = std::array<uint8_t, TokenBytes>;

// "BMST" and the game port, little-endian (Messages.ParseCheckIn reads a UInt16LittleEndian after the tag).
inline CheckInPacket checkIn(uint16_t gamePort) {
    return { uint8_t('B'), uint8_t('M'), uint8_t('S'), uint8_t('T'), uint8_t(gamePort & 0xFF), uint8_t(gamePort >> 8) };
}

// A master's answer to a check-in.
inline bool isCheckInReply(const uint8_t* data, std::size_t size) {
    return size >= ReplyTag.size() && std::string_view(reinterpret_cast<const char*>(data), ReplyTag.size()) == ReplyTag;
}

// A master's BMRQ: the tag, then the token its report has to carry back.
inline bool reportRequest(const uint8_t* data, std::size_t size, Token& token) {
    if (size < RequestTag.size() + TokenBytes ||
        std::string_view(reinterpret_cast<const char*>(data), RequestTag.size()) != RequestTag)
        return false;
    std::copy(data + RequestTag.size(), data + RequestTag.size() + TokenBytes, token.begin());
    return true;
}

// What the server tells the masters about itself (xp_serverlist.ini's Discord and World). Both empty: no report.
struct Report {
    std::string discord;            // an invite: the code, or a discord.gg or discord.com/invite link
    std::string world;              // the world's name, the same on each of its servers
};

inline bool hasReport(const Report& r) { return !r.discord.empty() || !r.world.empty(); }

namespace detail {

// A key and its value, each a str8; a longer value is cut to fit (a master keeps 64 characters of a world).
inline void addPair(std::vector<uint8_t>& out, std::string_view key, std::string_view value) {
    for (std::string_view s : { key, value.substr(0, MaxStr8Bytes) }) {
        out.push_back(uint8_t(s.size()));
        out.insert(out.end(), s.begin(), s.end());
    }
}

}

// BMRP: the tag, the token, the game port (little-endian), then key and value pairs (Messages.ParseReport): edition 1.23
// first, so a master keeps the server as 1.23, then discord and world when set.
inline std::vector<uint8_t> reportPacket(const Token& token, uint16_t gamePort, const Report& r) {
    std::vector<uint8_t> out(ReportTag.begin(), ReportTag.end());
    out.insert(out.end(), token.begin(), token.end());
    out.push_back(uint8_t(gamePort & 0xFF));
    out.push_back(uint8_t(gamePort >> 8));
    detail::addPair(out, "edition", Edition123);
    if (!r.discord.empty()) detail::addPair(out, "discord", r.discord);
    if (!r.world.empty()) detail::addPair(out, "world", r.world);
    return out;
}

struct Master {
    std::string host;               // a DNS name or a dotted IPv4 address, lower case
    uint16_t port = MasterPort;
};

namespace detail {

inline char lower(char c) { return (c >= 'A' && c <= 'Z') ? char(c - 'A' + 'a') : c; }

inline bool hostChar(char c) {
    return (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '.';
}

inline bool validHost(std::string_view h) {
    if (h.empty() || h.size() > MaxHostBytes || h.front() == '.' || h.front() == '-' || h.back() == '.') return false;
    for (const char c : h)
        if (!hostChar(c)) return false;
    return true;
}

inline bool parsePort(std::string_view s, uint16_t& port) {
    unsigned long v = 0;
    if (s.empty() || s.size() > 5) return false;
    for (const char c : s) {
        if (c < '0' || c > '9') return false;
        v = v * 10 + unsigned(c - '0');
    }
    if (v == 0 || v > 65535) return false;
    port = uint16_t(v);
    return true;
}

inline std::string_view trimmed(std::string_view s) {
    while (!s.empty() && (s.front() == ' ' || s.front() == '\t')) s.remove_prefix(1);
    while (!s.empty() && (s.back() == ' ' || s.back() == '\t' || s.back() == '\r')) s.remove_suffix(1);
    return s;
}

// "host" or "host:port".
inline bool parseMaster(std::string_view entry, Master& m) {
    const std::size_t colon = entry.find(':');
    m.port = MasterPort;
    if (colon != std::string_view::npos && !parsePort(entry.substr(colon + 1), m.port)) return false;
    m.host.clear();
    for (const char c : entry.substr(0, colon)) m.host += lower(c);
    return validHost(m.host);
}

// Each entry of a list: one a line or several with commas, text after # a comment, blanks skipped.
template <typename F>
void forEachEntry(std::string_view text, F f) {
    while (!text.empty()) {
        const std::size_t nl = text.find('\n');
        std::string_view line = text.substr(0, nl);
        text.remove_prefix(nl == std::string_view::npos ? text.size() : nl + 1);
        line = line.substr(0, line.find('#'));
        for (std::size_t comma; (comma = line.find(',')) != std::string_view::npos; line.remove_prefix(comma + 1))
            if (!trimmed(line.substr(0, comma)).empty()) f(trimmed(line.substr(0, comma)));
        if (!trimmed(line).empty()) f(trimmed(line));
    }
}

// The next argument of a command line; a quoted one is one argument, without its quotes.
inline bool nextArgument(std::string_view& s, std::string_view& arg) {
    while (!s.empty() && (s.front() == ' ' || s.front() == '\t')) s.remove_prefix(1);
    if (s.empty()) return false;
    const bool quoted = s.front() == '"';
    if (quoted) s.remove_prefix(1);
    const std::size_t end = quoted ? s.find('"') : s.find_first_of(" \t");
    arg = s.substr(0, end);
    s.remove_prefix(end == std::string_view::npos ? s.size() : end + (quoted ? 1 : 0));
    return true;
}

inline bool sameNoCase(std::string_view a, std::string_view b) {
    if (a.size() != b.size()) return false;
    for (std::size_t i = 0; i < a.size(); ++i)
        if (lower(a[i]) != lower(b[i])) return false;
    return true;
}

}

// The masters' list (data/masters.txt, or the ini's Masters): in order, each once, at most MaxMasters; an entry that is not
// a host or host:port is left out.
inline std::vector<Master> parseMasters(std::string_view text) {
    std::vector<Master> out;
    detail::forEachEntry(text, [&](std::string_view entry) {
        Master m;
        if (out.size() >= MaxMasters || !detail::parseMaster(entry, m)) return;
        for (const Master& o : out)
            if (o.host == m.host && o.port == m.port) return;
        out.push_back(std::move(m));
    });
    return out;
}

// The ini's Masters line for a list, as parseMasters reads it back: host:port, with commas between.
inline std::string mastersLine(const std::vector<Master>& masters) {
    std::string out;
    for (const Master& m : masters) out += (out.empty() ? "" : ", ") + m.host + ':' + std::to_string(m.port);
    return out;
}

// The masters a round checks in with, and whether the ini's Masters line should take them.
struct MasterChoice {
    std::vector<Master> use;
    bool save = false;
};

// Git's list when one was read, saved when the ini's line holds another, so a start while GitHub can't be reached still
// has it. Else the last list used (a list that can't be read or names no master changes nothing), which at start is the
// ini's.
inline MasterChoice chooseMasters(const std::vector<Master>& fromGit, const std::vector<Master>& last,
                                  const std::vector<Master>& ini, std::string_view iniLine) {
    if (fromGit.empty()) return { last.empty() ? ini : last, false };
    return { fromGit, mastersLine(fromGit) != iniLine };
}

// The game port nwn2server was started with: "-port 5122" on its command line (NWNX4's parameters), or 5121.
inline uint16_t gamePort(std::string_view commandLine) {
    std::string_view arg;
    while (detail::nextArgument(commandLine, arg)) {
        if (!detail::sameNoCase(arg, "-port")) continue;
        uint16_t port = DefaultGamePort;
        return detail::nextArgument(commandLine, arg) && detail::parsePort(arg, port) ? port : DefaultGamePort;
    }
    return DefaultGamePort;
}

}
