// The master's tests: dotnet run --project tests/Nwn2MasterServer.Tests. It prints each failure and returns how many
// there were. The network tests send UDP and HTTP on 127.0.0.1 only.

using Nwn2MasterServer.Tests;

TrackerTests.Run();
TextTests.Run();
await NetworkTests.RunAsync();

Console.WriteLine($"{(Checks.Failures > 0 ? "FAILED" : "passed")}: {Checks.Failures} failure(s)");
return Checks.Failures;
