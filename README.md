# Network QoS Manager

A small Windows app that shows how much network traffic each process and connection is using, and lets you
throttle uploads with Windows Policy-based QoS, without typing `New-NetQosPolicy` commands.

## Download

1. Get `NetQosManager.exe` from the [latest release](https://github.com/PRabahy/NetQosManager/releases/latest).
   It's a single small file with nothing to install.
2. Run it. The app isn't code-signed, so Windows SmartScreen may warn about an unknown publisher. If you trust it,
   choose **More info**, then **Run anyway**.
3. Click **Restart as administrator** to see per-connection speeds and to throttle uploads.

To remove it, delete the file. Limits created in the app last until you delete them or reboot.

## Features

- **Live traffic per connection**: process, PID, protocol, local and remote endpoints, upload and download
  rates and totals. Covers TCP and UDP over IPv4 and IPv6, including kernel traffic
  such as SMB file sharing (shown as `System`).
- **Light when idle**: while the window is minimized or completely covered by other windows, the list stops
  updating and only the counters are read, every 10 seconds. It catches up when the window shows again.
- **Group by process**: a tree view with one row per process and its connections nested underneath.
- **Update speed**: refresh every 1, 2 or 5 seconds. Slower updates use less CPU.
- **Sortable columns**: click a header to sort, click again to reverse.
- **Throttle uploads**: create a QoS throttle policy from a selected row, by application and/or remote port.
- **Policy list**: shows every QoS policy with its conditions, its limit and the upload currently flowing
  through it. Right-click to change a limit, delete, or copy as a PowerShell command.
- **Safety checks**: refuses rules that would throttle all upload traffic, and highlights any existing catch-all rule in red.

## Requirements

- Windows 11, or Windows 10 version 1903 or later, 64-bit. The app uses .NET Framework 4.8, which is part of Windows.
  Tested on Windows 11; Windows 10 should work but is untested.
- To build it yourself: the [.NET SDK](https://dotnet.microsoft.com/download), version 8 or later.
- Administrator rights for per-connection speeds and for changing policies. The app starts unelevated and
  offers **Restart as administrator**.

### Without administrator rights (limited view)

| Works | Needs admin |
|---|---|
| Every TCP/UDP connection with its owning process, addresses and TCP state | Per-connection upload/download speeds and byte totals |
| Total upload/download speed of the network adapters | Temporary (until reboot) QoS policies |
| Permanent QoS policies (read-only), sorting, tree view, copy, open file location | Creating, changing or deleting policies |

In the limited view, **Hide listening / closed** shows only active TCP connections.

## Build and run

```powershell
dotnet build -c Release
.\bin\Release\net48\NetQosManager.exe
```

### Self-test

A read-only, headless check that measures traffic for about 6 seconds and lists QoS policies. Run it from an
elevated prompt:

```powershell
.\bin\Release\net48\NetQosManager.exe --selftest .\selftest-report.txt
```

### Tests

Checks the lists, the dialogs, the main window and the requests sent to PowerShell, in under a minute. It uses
invisible windows and never creates, changes or deletes a policy. Copying is tested with the real clipboard, and
its text is put back afterwards. Run it from an elevated prompt too: that also covers traffic capture.

```powershell
dotnet run --project tests
```

## How it works

- **Traffic:** a real-time ETW session on the `Microsoft-Windows-Kernel-Network` provider (TCP/UDP send and
  receive events, IPv4 and IPv6). Bytes are counted per process and connection. Which side is local is
  decided by comparing against the machine's own addresses, and port byte order is detected automatically
  against the TCP table. TCP state and the limited view come from `GetExtendedTcpTable` /
  `GetExtendedUdpTable`, which don't need admin. Adapter totals come from the interface statistics.
- **Policies:** the app runs the built-in NetQos PowerShell cmdlets (`Get-`, `New-`, `Set-` and
  `Remove-NetQosPolicy`). User input is passed as base64-encoded JSON, never spliced into script text.

## Windows QoS limitations (observed on Windows 11 Home)

These were measured, not taken from documentation, and they shape what the app offers:

| Behavior | Result |
|---|---|
| `-PolicyStore ActiveStore` with `-IPDstPrefixMatchCondition` | The address condition is **silently dropped**. An address-only rule becomes a rule with no conditions and throttles **all** upload traffic. |
| Persistent store (no `-PolicyStore`) | Keeps the address, but the policy was **not enforced**. |
| ActiveStore by application, protocol or remote port | Works. A 100 Mbps cap held upload at 94–100 Mbps with no retransmits. |
| Policy names in ActiveStore | Lower-cased by Windows. |

So the app creates **temporary (until reboot) rules matched by application and/or remote port only**. A port
rule applies to that port on every remote host. Traffic sent by the `System` process (SMB) can only be
matched by port. QoS throttling affects **outbound** traffic only.

Some backup tools report a speed of 0 B/s while throttled even though data keeps flowing. Check the
amount backed up instead.

## License

[MIT](LICENSE)
