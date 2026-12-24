# Contributing

Bug reports and pull requests are welcome.

- **Bugs:** open an issue with your system, the version (Settings, About) and the day's log (Settings, Open log folder). Logs list your installed package names; remove anything you'd rather not share.
- **Security problems:** see [SECURITY.md](SECURITY.md) instead of opening an issue.

## Working on the code

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet test
dotnet run --project src/AppUltimator.App -- --demo
```

- `--demo` uses sample programs and never touches your computer.
- Parsers are tested against saved tool output in `tests/AppUltimator.Tests/Fixtures`. If a package manager's output breaks one, add that output as a fixture.
- New sources implement `IUpdateSource`. They must be an official channel, must not change anything during a scan, and must pass package names as arguments, never inside a shell string.
- `tests/linux` holds end-to-end tests that change installed packages. Run them only in CI or a throwaway machine.
