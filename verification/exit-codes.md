# AGT-22 local P2 verification record

Environment: cloud VM, Linux x86_64, user-level free .NET SDK 10.0.405 at `/home/user/.local/share/dotnet-agt22`.

| Step | Command | Exit | Result |
| --- | --- | --- | --- |
| Restore main | `dotnet restore Jellyfin.Plugin.SubtitleCat.csproj` | 0 | 12.4.0 Controller/Model packages restored |
| Build main | `dotnet build Jellyfin.Plugin.SubtitleCat.csproj -c Release --no-restore` | 0 | Build succeeded; 0 warnings, 0 errors |
| Offline tests | `dotnet test Tests/Jellyfin.Plugin.SubtitleCat.OfflineTests.csproj -c Release` | 0 | 1 passed, 0 failed, 0 skipped |
| Publish | `dotnet publish Jellyfin.Plugin.SubtitleCat.csproj -c Release -o publish/plugin --no-restore` | 0 | Plugin DLL, PDB, deps.json and manifest; no bundled MediaBrowser runtime assembly |
| Package | `zip -r dist/SubtitleCat.zip publish/plugin` + `sha256sum` | 0 | `dist/SubtitleCat.zip`, SHA-256 `35b78a1263f0159d992240ed4ef5dbe736c37c61fe53b1eb2f4bb61f5ed25d5f` |

Boundary: this record covers the local working tree only. No branch push, CI run, main merge, host deployment, or release publication was performed. Real Jellyfin host startup/plugin discovery remains unverified.
