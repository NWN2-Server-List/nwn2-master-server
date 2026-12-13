// Text a server sends, and the alerts that quote it.

using System.Text;
using Nwn2MasterServer.Protocol;
using static Nwn2MasterServer.Tests.Checks;
using static Nwn2MasterServer.Tests.Fakes;

namespace Nwn2MasterServer.Tests;

public static class TextTests
{
    public static void Run()
    {
        ADescriptionIsCutTo8192Bytes();
        ALongAlertDoesntHoldUpTheRest();
    }

    // A BNDR text can fill a datagram; 8192 bytes of it are kept (GOAT's MaxTextBytes), cut between characters.
    private static void ADescriptionIsCutTo8192Bytes()
    {
        var long1 = Details(new string('a', 60000), "Short");
        var bytes = Encoding.UTF8.GetByteCount(long1?.ServerDescription ?? "");
        Check(bytes == 8192 && long1?.ModuleDescription == "Short",
            $"a 60000-byte description was kept as {bytes} bytes");

        // 8190 bytes, then a 4-byte character that doesn't fit whole.
        var long2 = Details(new string('a', 8190) + "\U0001F600tail", "");
        Check(long2?.ServerDescription == new string('a', 8190),
            $"a character past 8192 bytes was kept or split: {long2?.ServerDescription.Length} UTF-16 units");
    }

    private static ServerDetails? Details(string serverDescription, string moduleDescription) =>
        Messages.ParseDetails([.. "BNDR"u8, .. Word(5121), .. Str32(serverDescription), .. Str32(moduleDescription),
            .. Str32("1765"), .. Word(9), .. Str32("https://example.org"), .. Str32("")]);

    // An alert too long for one Discord message is cut, so the ones after it are still posted.
    private static void ALongAlertDoesntHoldUpTheRest()
    {
        var alerts = Alerts(new Clock(), "http://127.0.0.1:9/not-sent"); // the service isn't started, so nothing is
        alerts.Post(new string('x', 3000));
        alerts.Post("The next alert.");
        var (first, second) = (alerts.TakeMessage(), alerts.TakeMessage()); // two posts, 10 s apart
        Check(first.Length is > 0 and <= 2000 && second == "The next alert.\n",
            $"after a 3000-character alert, the messages to post were {first.Length} and {second.Length} characters");
    }
}
