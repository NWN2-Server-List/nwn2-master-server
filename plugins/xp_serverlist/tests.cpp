// Tests for MasterCheckIn.h: build xp_serverlist_tests and run it; it prints each failure and returns how many there were.

#include <cstdio>
#include <string>
#include <vector>

#include "MasterCheckIn.h"

using namespace serverlist;

namespace {

int g_failures = 0;

void check(bool ok, const char* what) {
    if (ok) return;
    ++g_failures;
    std::printf("FAILED: %s\n", what);
}

std::string joined(const std::vector<Master>& v) {
    std::string out;
    for (const Master& m : v) out += (out.empty() ? "" : " ") + m.host + ':' + std::to_string(m.port);
    return out;
}

void theCheckInIsTheTagAndTheGamePortLittleEndian() {
    const CheckInPacket p = checkIn(5122);
    const uint8_t want[] = { 'B', 'M', 'S', 'T', 0x02, 0x14 };   // 5122 = 0x1402
    check(p.size() == 6, "a check-in is 6 bytes");
    for (std::size_t i = 0; i < p.size(); ++i) check(p[i] == want[i], "BMST then the port, low byte first");
}

void aReplyIsBmsr() {
    const uint8_t reply[] = { 'B', 'M', 'S', 'R', 0x40, 0, 0, 0 };   // Messages.CheckInReply
    const uint8_t request[] = { 'B', 'M', 'R', 'Q', 1, 2, 3, 4, 5, 6, 7, 8 };
    check(isCheckInReply(reply, sizeof(reply)), "the master's BMSR");
    check(!isCheckInReply(request, sizeof(request)), "a BMRQ is not the answer");
    check(!isCheckInReply(reply, 3), "too short");
}

void theMastersListIsReadInOrder() {
    const char* text =
        "# Masters a server checks in with (BMST to UDP 6121). One host or host:port a line; text after # is a comment.\n"
        "list.sundren.duckdns.org\r\n"
        "  NWN2Servers.ChrisVall.com   # our first\n"
        "nwn2servers.bgtscc.net:6122\n"
        "\n"
        "list.sundren.duckdns.org\n"
        "bad host.example.com\n"
        "-bad.example.com\n"
        "x.example.com:0\n"
        "x.example.com:70000\n"
        "x.example.com:61a\n"
        "127.0.0.1\n";
    check(joined(parseMasters(text)) ==
              "list.sundren.duckdns.org:6121 nwn2servers.chrisvall.com:6121 nwn2servers.bgtscc.net:6122 127.0.0.1:6121",
          "each master once, in order, lower case, the default port");
}

void theIniListTakesCommas() {
    check(joined(parseMasters("a.example.com, b.example.com:7000 ,,c.example.com")) ==
              "a.example.com:6121 b.example.com:7000 c.example.com:6121",
          "commas between masters");
}

void atMostMaxMasters() {
    std::string text;
    for (int i = 0; i < 40; ++i) text += "m" + std::to_string(i) + ".example.com\n";
    check(parseMasters(text).size() == MaxMasters, "the list is capped");
}

void theGamePortComesFromTheCommandLine() {
    check(gamePort("nwn2server.exe -moduledir \"bgserver2\" -port 5122 -home \"C:\\nwn2 home\" -cpu 3") == 5122,
          "NWNX4's parameters");
    check(gamePort("\"C:\\Program Files (x86)\\nwn2server.exe\" -servername \"BG -port 9\" -PORT 5123") == 5123,
          "a quoted -port is part of a name; any case");
    check(gamePort("nwn2server.exe -moduledir bgserver1") == DefaultGamePort, "no -port: 5121");
    check(gamePort("nwn2server.exe -port") == DefaultGamePort, "-port with nothing after it");
    check(gamePort("nwn2server.exe -port 99999") == DefaultGamePort, "a port out of range");
    check(gamePort("nwn2server.exe -servername \"\" -port 5124") == 5124, "an empty quoted argument");
}

void aBmrqCarriesTheToken() {
    const uint8_t request[] = { 'B', 'M', 'R', 'Q', 1, 2, 3, 4, 5, 6, 7, 8 };   // Messages.ReportRequest
    const uint8_t reply[] = { 'B', 'M', 'S', 'R', 0x40, 0, 0, 0 };
    Token token{};
    check(reportRequest(request, sizeof(request), token) && token == Token{ 1, 2, 3, 4, 5, 6, 7, 8 }, "the BMRQ's token");
    check(!reportRequest(request, sizeof(request) - 1, token), "a BMRQ cut short");
    check(!reportRequest(reply, sizeof(reply), token), "a BMSR is not a BMRQ");
}

void theReportIsEdition123ThenTheLinkAndTheWorld() {
    const std::vector<uint8_t> p = reportPacket(Token{ 1, 2, 3, 4, 5, 6, 7, 8 }, 5122, { "abc", "BG" });
    const std::string want = std::string("BMRP") + "\x01\x02\x03\x04\x05\x06\x07\x08" + "\x02\x14" +   // 5122 = 0x1402
                             "\x07" "edition" "\x04" "1.23" "\x07" "discord" "\x03" "abc" "\x05" "world" "\x02" "BG";
    check(std::string(p.begin(), p.end()) == want, "BMRP, the token, the port, then edition, discord and world as str8s");
}

void anEmptyValueIsLeftOutAndALongOneCut() {
    const std::size_t head = 4 + TokenBytes + 2;        // the tag, the token, the port
    const std::size_t edition = 1 + 7 + 1 + 4;          // "edition" "1.23"
    const std::vector<uint8_t> worldOnly = reportPacket(Token{}, 5121, { "", "W" });
    check(std::string(worldOnly.begin() + head, worldOnly.end()) ==
              std::string("\x07" "edition" "\x04" "1.23" "\x05" "world" "\x01" "W"),
          "no discord pair when the ini has none");
    const std::vector<uint8_t> longWorld = reportPacket(Token{}, 5121, { "", std::string(300, 'w') });
    check(longWorld.size() == head + edition + 1 + 5 + 1 + MaxStr8Bytes && longWorld[head + edition + 6] == 255,
          "a world past 255 bytes is cut to fit its str8");
    check(!hasReport({}) && hasReport({ "abc", "" }) && hasReport({ "", "W" }), "a report only with a link or a world");
}

}

void gitsListIsUsedAndSavedToTheIni() {
    const std::vector<Master> git = parseMasters("a.example\nb.example:7000\n");
    const MasterChoice c = chooseMasters(git, {}, parseMasters("old.example"), "old.example");
    check(joined(c.use) == "a.example:6121 b.example:7000", "git's list is used");
    check(c.save, "and saved when the ini's line holds another");
    check(chooseMasters(git, {}, {}, "").save, "and saved when the ini has no line");
    check(!chooseMasters(git, {}, {}, mastersLine(git)).save, "not saved again once the ini holds it");
}

void theLastListIsKeptWhileGitCantBeRead() {
    const std::vector<Master> last = parseMasters("a.example");
    const std::vector<Master> ini = parseMasters("old.example");
    check(joined(chooseMasters({}, last, ini, "old.example").use) == "a.example:6121", "the last list, not the ini's");
    check(joined(chooseMasters({}, {}, ini, "old.example").use) == "old.example:6121", "at start, the ini's");
    check(!chooseMasters({}, last, ini, "").save, "nothing is saved");
}

void theIniLineReadsBackAsTheSameList() {
    const std::vector<Master> m = parseMasters("a.example, b.example:7000, 10.0.0.1");
    check(joined(parseMasters(mastersLine(m))) == joined(m), "mastersLine reads back as the same list");
    check(mastersLine(m) == "a.example:6121, b.example:7000, 10.0.0.1:6121", "host:port, with commas between");
}

int main() {
    gitsListIsUsedAndSavedToTheIni();
    theLastListIsKeptWhileGitCantBeRead();
    theIniLineReadsBackAsTheSameList();
    theCheckInIsTheTagAndTheGamePortLittleEndian();
    aReplyIsBmsr();
    theMastersListIsReadInOrder();
    theIniListTakesCommas();
    atMostMaxMasters();
    theGamePortComesFromTheCommandLine();
    aBmrqCarriesTheToken();
    theReportIsEdition123ThenTheLinkAndTheWorld();
    anEmptyValueIsLeftOutAndALongOneCut();
    std::printf("%s: %d failure(s)\n", g_failures ? "FAILED" : "passed", g_failures);
    return g_failures;
}
