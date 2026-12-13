"""python -m unittest, in this folder. Nothing here reaches the network or Discord."""

import unittest

import bot


def row(address, name, players=0, maximum=96, world="", online=True, ip="203.0.113.10", module="example"):
    return {
        "address": address, "ip": ip, "name": name, "module": module, "world": world,
        "online": online, "players": {"active": players, "max": maximum},
    }


ROWS = [
    row("play.example.org:5121", "Example South", 20, world="Example World"),
    row("play.example.org:5122", "Example North", 5, world="example world"),
    row("203.0.113.20:5121", "<c=#ff0000>Another</c> Server", 7, ip="203.0.113.20", module="another"),
    {"address": "no port"}, "not an object",
]


class Select(unittest.TestCase):
    def setUp(self):
        bot.SERVER_ADDRESSES, bot.WORLD_NAME, bot.MODULE_NAME = [], "", ""

    def test_a_world_takes_every_server_of_that_name_whatever_its_case(self):
        bot.WORLD_NAME = "EXAMPLE WORLD"
        reading = bot.Reading(tuple(bot.select(ROWS, set())))
        self.assertEqual(["Example South", "Example North"], [s.name for s in reading.servers])
        self.assertEqual((25, 192), (reading.players, reading.maximum))

    def test_an_address_matches_as_listed_or_as_ip_and_port(self):
        bot.SERVER_ADDRESSES = ["x"]
        self.assertEqual(["Example North"], [s.name for s in bot.select(ROWS, {"play.example.org:5122"})])
        self.assertEqual(["Example South"], [s.name for s in bot.select(ROWS, {"203.0.113.10:5121"})])

    def test_a_module_name_matches_exactly(self):
        bot.MODULE_NAME = "another"
        self.assertEqual(["Another Server"], [s.name for s in bot.select(ROWS, set())])

    def test_a_list_that_is_not_a_list_selects_nothing(self):
        bot.WORLD_NAME = "Example World"
        self.assertEqual([], bot.select({"servers": 1}, set()))


class Text(unittest.TestCase):
    def setUp(self):
        bot.SERVER_ADDRESSES, bot.WORLD_NAME, bot.MODULE_NAME = [], "Example World", ""
        self.world = bot.select(ROWS, set())

    def test_the_status_is_the_total_of_the_servers_online(self):
        south, north = self.world
        reading = bot.Reading((south, bot.replace(north, online=False)))
        self.assertEqual("20/96 players online", bot.status_text(reading))
        self.assertEqual("server offline", bot.status_text(bot.Reading((bot.replace(south, online=False),))))
        self.assertEqual("population: unavailable", bot.status_text(None))

    def test_the_command_lists_each_server_of_a_world(self):
        south, north = self.world
        self.assertEqual(
            "**Example World**: 20/96 players online\nExample South: 20/96\nExample North: offline",
            bot.describe(bot.Reading((south, bot.replace(north, online=False)))),
        )

    def test_one_server_is_one_line_under_its_own_name(self):
        self.assertEqual("**Example South**: 20/96 players online", bot.describe(bot.Reading(self.world[:1])))

    def test_servers_of_one_name_show_their_address(self):
        same = tuple(bot.replace(s, name="Example") for s in self.world)
        self.assertIn("Example (play.example.org:5122): 5/96", bot.describe(bot.Reading(same)))

    def test_server_text_cannot_format_or_mention(self):
        server = bot.replace(self.world[0], name="**bold** @everyone")
        text = bot.describe(bot.Reading((server,)))
        self.assertNotIn("@everyone", text)
        self.assertIn(r"\*\*bold\*\*", text)

    def test_mirror_lines_drop_comments_and_trailing_slashes(self):
        text = "# a comment\nhttps://list.example.org/  # ours\n\nnot a url\nhttp://other.example:5080\n"
        self.assertEqual(["https://list.example.org", "http://other.example:5080"], bot._parse_mirror_lines(text))


class Alerts(unittest.TestCase):
    def setUp(self):
        bot._notes.clear()
        bot._alerts.clear()
        self.addCleanup(setattr, bot, "ALERT_CHANNEL_ID", 0)

    def test_nothing_is_gathered_without_an_alert_channel(self):
        bot._note("mirror", "https://list.example.org: no answer")
        self.assertEqual([], bot._alerts)

    def test_a_note_is_gathered_once_until_it_changes(self):
        bot.ALERT_CHANNEL_ID = 123
        for _ in range(3):
            bot._note("mirror", "https://list.example.org: no answer")
        bot._note("mirror", None)
        bot._note("source", "Player counts come from https://list.example.org", bot.logging.INFO)
        bot._note("status", "Status: 1/96 players online", bot.logging.INFO, alert=False)
        self.assertEqual(
            ["\N{WARNING SIGN} https://list.example.org: no answer", "Player counts come from https://list.example.org"],
            bot._alerts,
        )


if __name__ == "__main__":
    unittest.main()
