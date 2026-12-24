using System.Text;
using AppUltimator.Core.Models;

namespace AppUltimator.Tests;

/// <summary>Answers commands from a function and records them.</summary>
internal sealed class FakeRunner(Func<string, IReadOnlyList<string>, ProcessResult> answer) : IProcessRunner
{
    public List<(string Tool, IReadOnlyList<string> Args)> Calls { get; } = [];

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null, Encoding? outputEncoding = null)
    {
        lock (Calls)
        {
            Calls.Add((fileName, arguments));
        }

        return Task.FromResult(answer(fileName, arguments));
    }

    public static ProcessResult Ok(string output = "") => new(0, output, string.Empty);
}
