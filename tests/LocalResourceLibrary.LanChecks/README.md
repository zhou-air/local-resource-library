# LAN preview functional and security checks

Run from the repository root:

```powershell
dotnet run --project tests/LocalResourceLibrary.LanChecks -c Release
```

These 16 executable checks start the actual ASP.NET Core preview service on temporary ports and use real loopback HTTP, streaming SSE and raw TCP requests. Each check creates its own temporary SQLite library and files. No personal library is opened, WinUI is not launched, the Windows shell is never used to open a resource, and no source-file hashes or visual checks are performed.

Coverage includes:

- Idempotent startup, receiver static assets, address refresh, clean listener shutdown, occupied-port failure cleanup and empty-session restart.
- Bearer pairing, incorrect/missing credentials, exact receiver Origin checks, separate preview origins, absent CORS grants and prevention of management calls from preview content.
- Pending sends, repeated sends with distinct entry IDs, stable Item IDs, resource display names, exact original website URLs, unchanged desktop open counts and no Windows paths in API/error responses.
- Initial and live SSE snapshots, reconnect/refresh recovery, connected receiver counts, clear notifications and grant revocation while retaining original files and library records.
- Unmodified HTML plus nested CSS, JavaScript, fonts and Unicode/space/literal-percent image paths; a registered filename containing literal percent escapes; native image/PDF/text/Markdown MIME; unchanged bytes; HEAD and PDF byte-range requests.
- Unsupported/missing resources, record deletion, moved/replaced files, explicit path repairs, unsent resources and confinement of non-HTML grants to their individual files.
- Raw requests containing nine traversal/absolute-path variants and ten reserved DOS device-name variants; invalid grants; directory junction escapes created both before and after sending; registered HTML paths through a junction.
- Concurrent independent Core metadata writes, preview sends and API reads against the same SQLite database without losing memberships or modifying source contents.

On Windows, junction fixtures use `mklink /J` without elevation and cleanup removes the junction itself before deleting the fixture directory. SSE disconnect detection is allowed up to 15 seconds because the service heartbeat interval is 10 seconds.

These checks establish server behavior and the receiver's native-tab link declaration. They do not execute the JavaScript in a real browser, validate a physical tablet, test Windows Firewall/network reachability from another device, verify a browser PDF/image decoder or perform visual acceptance. The first physical-device connection still needs checking on the user's actual Wi-Fi and tablet browser.
