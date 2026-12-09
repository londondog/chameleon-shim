# chameleon-shim

This is a drop-in, pure-managed replacement for **iNTERFACEWARE Chameleon's `CHM_CSHARP.dll`**, as used by the
**Medcon / Philips Cardiology Information System Interface Server** to import **GE Mac-Lab** hemodynamic HL7 files
(the "Hemolink" interface).

Hemolink uses Chameleon for one step only: turning the Mac-Lab HL7 message into XML (`HL7Wrapper.ConvertHL72XML`).
The original wrapper P/Invokes the native engine `CHM_LIB3.dll`. Chameleon is discontinued, so when that engine is
missing every import fails with:

```
Tracker: General Exception: Unable to load DLL 'CHM_LIB3': The specified module could not be found. (Exception from HRESULT: 0x8007007E)
Error: Tracker: Pre-processing failed: It seems that Chameleon, 3rd party application, was not installed on this machine.
```

This assembly keeps the same identity and the small API surface that Interface Server calls. It parses the Mac-Lab
HL7 itself and returns the XML Interface Server expects, so it **doesn't need `CHM_LIB3.dll`**. Interface Server, the
Hemolink interface configuration and the rest of the pipeline (maps, lookups, DB writes) stay unchanged.

> **Unofficial.** This project isn't affiliated with or endorsed by iNTERFACEWARE, Philips, Change Healthcare or GE.
> Replacing a vendor DLL is an unsupported change: test it on a non-production system first, and keep the original
> so you can roll back. It contains no vendor code.

| | |
|---|---|
| Identity | `CHM_CSHARP, Version=1.0.0.113, Culture=neutral, PublicKeyToken=1f86c89b8169e57b` (same as the original) |
| Signing | **Delay-signed** with the original's **public** key (`CHM_CSHARP.public.snk`, extracted from the vendor DLL). The private key isn't available, so every machine that loads it needs a strong-name **skip entry** (see below). |
| Target | net48, AnyCPU, so it loads into the 32-bit `InterfaceServer.DispatcherService.exe` |
| API | `DynamicEngine`/`Engine`: `ctor`, `Load(vmd)`, `TranslateMessageToXml(hl7)`, `Dispose()`; `ChameleonException`. That's all Interface Server calls. |
| Scope | Mac-Lab ORU^R01 (HL7 2.3), as described by `HL7ToXMLMacLab.vmd`. The `.vmd` path is checked but not interpreted, because the grammar is built in. |

The XML contract and the design are in [docs/DESIGN.md](docs/DESIGN.md).

## Build

Requires the .NET SDK (any recent version). The reference assemblies for net48 come from NuGet.

```bash
dotnet build src -c Release      # -> src/bin/Release/net48/CHM_CSHARP.dll
```

## Strong-name skip entry (required on every machine)

The DLL carries the vendor's public key but no real signature. .NET Framework loads a **delay-signed** assembly only
if its key is on the strong-name skip list. Add the entry once per machine, in **both** registry views; the dispatcher
is 32-bit, so the `Wow6432Node` entry is the one that matters. Run this in an **elevated** PowerShell (a non-elevated
window either fails or silently creates nothing):

```powershell
New-Item 'HKLM:\SOFTWARE\Microsoft\StrongName\Verification\*,1f86c89b8169e57b' -Force | Out-Null
New-Item 'HKLM:\SOFTWARE\Wow6432Node\Microsoft\StrongName\Verification\*,1f86c89b8169e57b' -Force | Out-Null
```

This is the registry equivalent of `sn -Vr *,1f86c89b8169e57b`, and it only affects assemblies signed with the Chameleon
key. A STIG scan may flag a non-empty `StrongName\Verification` key, so get your security team to sign off on it.

**Check before restarting anything.** This loads the DLL in a new 32-bit process and should print the assembly name:

```powershell
& "$env:WINDIR\SysWOW64\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "[Reflection.Assembly]::LoadFrom('<ApplicationServer folder>\CHM_CSHARP.dll').FullName"
```

### Hardened servers: why delay-signing and not public signing

`Strong name validation failed. (Exception from HRESULT: 0x8013141A)` in the dispatcher log means the DLL was rejected
when it loaded.

- Windows' default **strong-name bypass** skips signature checks for full-trust apps that load from their own folder.
  On a default server, a public-signed build would load.
- STIG **V-225231** sets `AllowStrongNameBypass = 0` under `HKLM\SOFTWARE\[Wow6432Node\]Microsoft\.NETFramework`.
  The CLR then checks every signature, and the blank one fails.
- A **public-signed** DLL is flagged as fully signed, so the skip list is **ignored** for it. A **delay-signed** DLL
  isn't flagged, so the skip list applies. Bypass doesn't cover delay-signed DLLs either, which is why the skip entry
  is needed on every machine, hardened or not.
- Don't fix it with `AllowStrongNameBypass = 1`, which reverses the STIG for every .NET app on the server.
- `regsvr32` doesn't apply, because this is a .NET assembly, not COM.

## Deploy

The DLL goes in the Interface Server application folder: the one that holds `InterfaceServer.Runtime.dll` and the
original `CHM_CSHARP.dll`, typically `<install drive>:\ChangeHealthcare\ApplicationServer`. Run the commands in an
**elevated** PowerShell. Add the skip entry first, and stop the watcher before the dispatcher so it doesn't restart it
halfway through.

```powershell
$app = '<ApplicationServer folder>'
$new = '<path to>\CHM_CSHARP.dll'          # from src\bin\Release\net48\

Stop-Service 'Medcon Dispatcher Watcher Service'
Stop-Service 'Medcon Dispatcher Service'

# keep the vendor original (once)
if (-not (Test-Path "$app\CHM_CSHARP.dll.chameleon-original")) { Copy-Item "$app\CHM_CSHARP.dll" "$app\CHM_CSHARP.dll.chameleon-original" }
Copy-Item $new "$app\CHM_CSHARP.dll" -Force

Start-Service 'Medcon Dispatcher Service'
Start-Service 'Medcon Dispatcher Watcher Service'
[Reflection.AssemblyName]::GetAssemblyName("$app\CHM_CSHARP.dll").FullName   # expect ...1f86c89b8169e57b
(Get-Item "$app\CHM_CSHARP.dll").VersionInfo.ProductName                    # expect "CHM_CSHARP replacement ..."
```

If the copy fails because the file is in use, also stop `Medcon Interface Adapter Service`, then start it again
afterwards. Check that `CHM_CSHARP` isn't in the GAC, because a GAC copy would be loaded instead.

**Test:** drop a Mac-Lab file into the Hemolink pickup folder, then read the dispatcher track text
(`T_CON_DISPATCHER_TRACK_TEXT`, `text_type_id = 1`, joined from `T_CON_INBOUND_EVENT_TRACK.disp_track_id`). The log
should now get past "Chameleon conversion started" to "Chameleon conversion passed".

**Rollback:**

```powershell
Stop-Service 'Medcon Dispatcher Watcher Service'; Stop-Service 'Medcon Dispatcher Service'
Copy-Item "$app\CHM_CSHARP.dll.chameleon-original" "$app\CHM_CSHARP.dll" -Force
Start-Service 'Medcon Dispatcher Service'; Start-Service 'Medcon Dispatcher Watcher Service'
```

**Upgrades:** a vendor patch may put the original DLL back. Re-deploy after upgrades, and check the identity line above.

## Diagnostics

Both are off by default. Create the folder next to the DLL to switch one on, and delete it to switch it off.

| Folder | What it writes |
|---|---|
| `ChmShimLog` | Appends one block per message to `ChmShimLog\hemolink_yyyyMMdd.log`: message header, segment counts, OBR groups and hemo conditions with OBX counts, **OBX types and groups that `SchemaMacLab.xml` will silently remove** (Interface Server's schema filter drops them without any tracker warning), renamed identifiers, invalid DOB, and `32767`/`***` "no value" counts. **No patient identifiers are written.** |
| `ChmShimDump` | Writes `<timestamp>_in.hl7` and `<timestamp>_out.xml` for every conversion (only the input if the conversion failed). **This contains patient data**, so only switch it on for troubleshooting, and clean it up afterwards. |

## Mac-Lab 6.8 compatibility

- Mac-Lab 6.8 sends `HemoMeas_Mean_Pressure`, but the stock MacLab maps expect `HemoMeas_MeanPressure`. Without a
  fix, mean-only sites (VEN, RA, …) are dropped. The shim renames it.
- Other 6.8 differences are **downstream of the shim**, and the shim doesn't fix them yet:
  - PCI is split into `Event_Intervention_Lesion/Treatment/Supply/Attempt`, but the template expects a single
    `Event_Intervention`.
  - Custom fields arrive as `Custom_Field^<guid>^<label>`.
  - Several phase and site names have no row in `LookupMacLab.xml`.

  The `ChmShimLog` warnings show which of these affect a given message.

## License

[MIT](LICENSE)
