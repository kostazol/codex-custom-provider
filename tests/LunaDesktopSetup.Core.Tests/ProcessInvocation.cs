namespace LunaDesktopSetup.Core.Tests;

internal sealed record ProcessInvocation(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, IReadOnlyDictionary<string, string>? Environment, TimeSpan Timeout);
