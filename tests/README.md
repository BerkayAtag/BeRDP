# Tests

Everything below runs on Windows with the .NET 10 SDK. The **Validate BeRDP** workflow runs the first four on every pull request.

| What | Command |
|---|---|
| Regression checks: server, directory sign-in, desktop client and its windows, RDP sign-in | `dotnet run --project tests/BeRdp.Regression -c Release` |
| Setup helper self-test | `dotnet run --project src/BeRdp.ServiceSetup -c Release -- --self-test` |
| Real API, console in a browser and all console checks | `node tests/Smoke.Web.cjs` |
| Real installation, reinstallation and removal | `tests/Smoke.Installers.ps1`, only on a disposable GitHub-hosted runner |
| HTTPS in a Linux container | `pwsh -NoProfile -File tests/Smoke.Docker.ps1` |

Add `-- client` to the first command to run only the desktop client checks.

## Browser checks

`Smoke.Web.cjs` builds nothing. Build `src/BeRdp.Backend` and `src/BeRdp.AdminConsole` in Release first.

Install Playwright outside the repository, set `NODE_PATH` to its `node_modules`, and optionally set `PLAYWRIGHT_CHROMIUM_EXECUTABLE` to an installed Edge or Chrome. The script needs ports 5501 and 5517. It uses random credentials and a temporary database, stops the processes it started and leaves its screenshots in the temporary folder. `AdminConsole.Regression.js` holds the console checks and is loaded by it.

## Pictures for the documentation

```powershell
node tests/Screenshots.Web.cjs                                             # console
dotnet run --project tests/BeRdp.Regression -c Release -- pictures docs/ui  # desktop client
```

Both draw the real screens in light and dark, filled with a made-up company.

## Limits

- No test uses a real Active Directory, Kerberos, Group Policy, Remote Credential Guard or RDP host. `FakeDirectory.cs` stands in for the directory. See [the validation record](../docs/VALIDATION.md).
- `Smoke.Installers.ps1` stops if it finds an existing BeRDP installation. Do not run it on your own computer.
- `Smoke.Docker.ps1` needs Docker with Linux containers, PowerShell 7 and Python 3. It does not cover Windows setup, the desktop client or Active Directory.
- `DemoFixture.cs` contains synthetic accounts for the tests. Never link it into production code.
- `Invoke-BugfixSmokeTests.ps1` and `Invoke-ServerConfigurationTests.ps1` describe legacy deployments and are not part of the release checks.
