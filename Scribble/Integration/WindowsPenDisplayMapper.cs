using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scribble.Integration;

public enum PointerDeviceKind : uint
{
    IntegratedPen = 1,
    ExternalPen = 2,
    Touch = 3,
    TouchPad = 4
}

public sealed record PointerDeviceEntry(
    IntPtr DeviceHandle,
    PointerDeviceKind Kind,
    IntPtr MonitorHandle,
    string ProductName,
    string RawDeviceName);

public sealed record PenDisplayMappingResult(
    bool Success,
    string? DisplayName = null,
    string? MonitorInterfaceId = null,
    int MappedPenCount = 0,
    int MappedTouchCount = 0,
    bool RequiresElevation = false,
    bool RegistryPersisted = false,
    string? Error = null);

/// <summary>
/// Maps Windows pen digitizers (and companion touch digitizers sharing the same HID hardware prefix)
/// to the monitor currently hosting the Scribble window.
/// </summary>
public static partial class WindowsPenDisplayMapper
{
    public const string HelperFlag = "--map-pen-display";
    public const string ResultFileFlag = "--result-file";
    public const string DigimonRegistrySubKey = @"SOFTWARE\Microsoft\Wisp\Pen\Digimon";
    public const string MappingChangedMessage = "TabletPCDigitizerMappingChanged";

    private const int DigimonKeyPrefix = 20;
    private const uint MonitorDefaultToNearest = 2;
    private const uint EddGetDeviceInterfaceName = 1;
    private const uint DisplayDeviceActive = 1;
    private const uint RidiDeviceName = 0x20000007;
    private const uint KeySetValue = 0x0002;
    private const uint KeyWow6464Key = 0x0100;
    private const uint RegSz = 1;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private const int ErrorAccessDenied = 5;
    private const int ErrorCancelled = 1223;

    private static readonly IntPtr HkeyLocalMachine = unchecked((IntPtr)(int)0x80000002);
    private static readonly IntPtr HwndBroadcast = new(0xffff);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    [GeneratedRegex(@"&Col[0-9A-Fa-f]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HidCollectionSuffixRegex();

    public static string FormatDigimonRegistryValueName(string rawDeviceName)
    {
        string cleaned = (rawDeviceName ?? string.Empty).Trim().TrimEnd('\0');
        return $"{DigimonKeyPrefix}-{cleaned}";
    }

    public static string? ExtractHidHardwarePrefix(string? rawDeviceName)
    {
        if (string.IsNullOrWhiteSpace(rawDeviceName))
        {
            return null;
        }

        string cleaned = rawDeviceName.Trim().TrimEnd('\0');
        string[] parts = cleaned.Split('#');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
        {
            return null;
        }

        string hardwareId = HidCollectionSuffixRegex().Replace(parts[1], string.Empty);
        if (string.IsNullOrWhiteSpace(hardwareId))
        {
            return null;
        }

        return $"{parts[0]}#{hardwareId}";
    }

    public static IReadOnlyList<PointerDeviceEntry> SelectTargetDevices(IReadOnlyList<PointerDeviceEntry> allDevices)
    {
        ArgumentNullException.ThrowIfNull(allDevices);

        var penDevices = new List<PointerDeviceEntry>();
        var penPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var device in allDevices)
        {
            if (device.Kind is PointerDeviceKind.IntegratedPen or PointerDeviceKind.ExternalPen)
            {
                penDevices.Add(device);
                string? prefix = ExtractHidHardwarePrefix(device.RawDeviceName);
                if (!string.IsNullOrWhiteSpace(prefix))
                {
                    penPrefixes.Add(prefix);
                }
            }
        }

        if (penDevices.Count == 0)
        {
            return [];
        }

        var selected = new List<PointerDeviceEntry>(penDevices);
        foreach (var device in allDevices)
        {
            if (device.Kind != PointerDeviceKind.Touch)
            {
                continue;
            }

            string? prefix = ExtractHidHardwarePrefix(device.RawDeviceName);
            if (!string.IsNullOrWhiteSpace(prefix) && penPrefixes.Contains(prefix))
            {
                selected.Add(device);
            }
        }

        return selected;
    }

    public static string FormatDisplayLabel(string monitorDeviceName, string? adapterName)
    {
        string cleaned = (monitorDeviceName ?? string.Empty).Trim().TrimEnd('\0');
        const string devicePrefix = @"\\.\";
        string shortName = cleaned.StartsWith(devicePrefix, StringComparison.OrdinalIgnoreCase)
            ? cleaned[devicePrefix.Length..]
            : cleaned;

        if (!string.IsNullOrWhiteSpace(adapterName))
        {
            return $"{shortName} ({adapterName.Trim()})";
        }

        return shortName;
    }

    public static bool TryParseHelperArguments(
        string[] args,
        out string? monitorDeviceName,
        out string? resultFilePath)
    {
        monitorDeviceName = null;
        resultFilePath = null;

        if (args is null || args.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], HelperFlag, StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                monitorDeviceName = args[i + 1];
                i++;
            }
            else if (string.Equals(args[i], ResultFileFlag, StringComparison.Ordinal) &&
                     !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                resultFilePath = args[i + 1];
                i++;
            }
        }

        return !string.IsNullOrWhiteSpace(monitorDeviceName) &&
               !string.IsNullOrWhiteSpace(resultFilePath);
    }

    public static ProcessStartInfo BuildElevatedHelperStartInfo(
        string? processPath,
        string? entryAssemblyLocation,
        string monitorDeviceName,
        string resultFilePath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
        {
            throw new InvalidOperationException("Could not determine the executable path to elevate.");
        }

        var argsBuilder = new StringBuilder();
        string fileName = Path.GetFileName(processPath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(entryAssemblyLocation))
        {
            argsBuilder.Append('"').Append(entryAssemblyLocation).Append("\" ");
        }

        argsBuilder
            .Append(HelperFlag)
            .Append(" \"")
            .Append(monitorDeviceName)
            .Append("\" ")
            .Append(ResultFileFlag)
            .Append(" \"")
            .Append(resultFilePath)
            .Append('"');

        return new ProcessStartInfo
        {
            FileName = processPath,
            Arguments = argsBuilder.ToString(),
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
    }

    public static string SerializeResult(PenDisplayMappingResult result) =>
        JsonSerializer.Serialize(result, JsonOptions);

    public static PenDisplayMappingResult? DeserializeResult(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PenDisplayMappingResult>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<PenDisplayMappingResult> MapWindowMonitorAsync(
        IntPtr windowHandle,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new PenDisplayMappingResult(
                Success: false,
                Error: "Pen display mapping is only supported on Windows.");
        }

        if (windowHandle == IntPtr.Zero)
        {
            return new PenDisplayMappingResult(
                Success: false,
                Error: "Could not locate the Scribble window handle.");
        }

        var (hMonitor, monitorDeviceName, displayLabel, monitorInterfaceId) = await Task.Run(
            () => ResolveMonitorForWindow(windowHandle),
            cancellationToken).ConfigureAwait(false);

        if (hMonitor == IntPtr.Zero || string.IsNullOrWhiteSpace(monitorDeviceName))
        {
            return new PenDisplayMappingResult(
                Success: false,
                Error: "Could not determine which display this window is on.");
        }

        var inProcessResult = await Task.Run(
            () => MapMonitorInProcess(
                hMonitor,
                displayLabel,
                monitorInterfaceId,
                allowElevationHint: true),
            cancellationToken).ConfigureAwait(false);

        if (!inProcessResult.RequiresElevation)
        {
            return inProcessResult;
        }

        string tempResultPath = Path.Combine(
            Path.GetTempPath(),
            $"scribble_pen_map_{Guid.NewGuid():N}.json");

        try
        {
            var startInfo = BuildElevatedHelperStartInfo(
                Environment.ProcessPath,
                Assembly.GetEntryAssembly()?.Location,
                monitorDeviceName,
                tempResultPath);

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return new PenDisplayMappingResult(
                    Success: false,
                    DisplayName: displayLabel,
                    Error: "Pen display mapping cancelled (administrator permission required).");
            }

            if (process is null)
            {
                return new PenDisplayMappingResult(
                    Success: false,
                    DisplayName: displayLabel,
                    Error: "Could not launch elevated helper to map pen input.");
            }

            using (process)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new PenDisplayMappingResult(
                        Success: false,
                        DisplayName: displayLabel,
                        Error: "Timed out waiting for elevated pen display mapping.");
                }
            }

            if (!File.Exists(tempResultPath))
            {
                return new PenDisplayMappingResult(
                    Success: false,
                    DisplayName: displayLabel,
                    Error: $"Failed to map pen input to {displayLabel} (no helper result produced).");
            }

            string resultJson = await File.ReadAllTextAsync(tempResultPath, Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);
            return DeserializeResult(resultJson) ?? new PenDisplayMappingResult(
                Success: false,
                DisplayName: displayLabel,
                Error: $"Failed to map pen input to {displayLabel} (invalid helper response).");
        }
        finally
        {
            TryDeleteFile(tempResultPath);
        }
    }

    public static int RunElevatedHelper(string monitorDeviceName, string resultFilePath)
    {
        PenDisplayMappingResult result;
        try
        {
            result = OperatingSystem.IsWindows()
                ? MapMonitorByDeviceNameInProcess(monitorDeviceName)
                : new PenDisplayMappingResult(
                    Success: false,
                    Error: "Pen display mapping is only supported on Windows.");
        }
        catch (Exception ex)
        {
            result = new PenDisplayMappingResult(
                Success: false,
                Error: $"Pen display mapping failed: {ex.Message}");
        }

        try
        {
            string? parentDir = Path.GetDirectoryName(resultFilePath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            File.WriteAllText(resultFilePath, SerializeResult(result), Encoding.UTF8);
        }
        catch
        {
            return 1;
        }

        return result.Success ? 0 : 1;
    }

    private static PenDisplayMappingResult MapMonitorByDeviceNameInProcess(string monitorDeviceName)
    {
        IntPtr targetMonitor = FindMonitorHandleByDeviceName(monitorDeviceName);
        if (targetMonitor == IntPtr.Zero)
        {
            return new PenDisplayMappingResult(
                Success: false,
                DisplayName: FormatDisplayLabel(monitorDeviceName, adapterName: null),
                Error: $"Display '{monitorDeviceName}' is no longer connected.");
        }

        var (_, resolvedName, displayLabel, monitorInterfaceId) = ResolveMonitorDetails(targetMonitor);
        if (string.IsNullOrWhiteSpace(resolvedName))
        {
            displayLabel = FormatDisplayLabel(monitorDeviceName, adapterName: null);
        }

        return MapMonitorInProcess(
            targetMonitor,
            displayLabel,
            monitorInterfaceId,
            allowElevationHint: false);
    }

    private static PenDisplayMappingResult MapMonitorInProcess(
        IntPtr targetMonitorHandle,
        string displayLabel,
        string? monitorInterfaceId,
        bool allowElevationHint)
    {
        var allDevices = EnumeratePointerDevices();
        var targets = SelectTargetDevices(allDevices);
        if (targets.Count == 0)
        {
            return new PenDisplayMappingResult(
                Success: false,
                DisplayName: displayLabel,
                Error: "No pen digitizer found. Connect your tablet and try again.");
        }

        bool allApiSucceeded = true;
        bool sawAccessDenied = false;
        int lastError = 0;

        foreach (var device in targets)
        {
            if (!TrySetDisplayMapping(device.DeviceHandle, targetMonitorHandle, out int win32Error))
            {
                allApiSucceeded = false;
                lastError = win32Error;
                if (win32Error == ErrorAccessDenied)
                {
                    sawAccessDenied = true;
                }
            }
        }

        var refreshedDevices = EnumeratePointerDevices();
        bool allVerifiedMapped = VerifyTargetsMappedToMonitor(targets, refreshedDevices, targetMonitorHandle);

        bool registryPersisted = false;
        if (allApiSucceeded && allVerifiedMapped && !string.IsNullOrWhiteSpace(monitorInterfaceId))
        {
            registryPersisted = TryPersistDigimonMappings(targets, monitorInterfaceId);
        }

        if (allApiSucceeded && allVerifiedMapped)
        {
            BroadcastMappingChanged();

            int mappedPenCount = 0;
            int mappedTouchCount = 0;
            foreach (var device in targets)
            {
                if (device.Kind == PointerDeviceKind.Touch)
                {
                    mappedTouchCount++;
                }
                else
                {
                    mappedPenCount++;
                }
            }

            return new PenDisplayMappingResult(
                Success: true,
                DisplayName: displayLabel,
                MonitorInterfaceId: monitorInterfaceId,
                MappedPenCount: mappedPenCount,
                MappedTouchCount: mappedTouchCount,
                RequiresElevation: false,
                RegistryPersisted: registryPersisted);
        }

        if (allowElevationHint && (sawAccessDenied || !allVerifiedMapped))
        {
            return new PenDisplayMappingResult(
                Success: false,
                DisplayName: displayLabel,
                MonitorInterfaceId: monitorInterfaceId,
                RequiresElevation: true,
                Error: $"Administrator permission required to map pen input (Win32 error {lastError}).");
        }

        return new PenDisplayMappingResult(
            Success: false,
            DisplayName: displayLabel,
            MonitorInterfaceId: monitorInterfaceId,
            Error: $"Failed to map pen input to {displayLabel} (Win32 error {lastError}).");
    }

    private static bool VerifyTargetsMappedToMonitor(
        IReadOnlyList<PointerDeviceEntry> targets,
        IReadOnlyList<PointerDeviceEntry> refreshedDevices,
        IntPtr targetMonitorHandle)
    {
        foreach (var target in targets)
        {
            PointerDeviceEntry? match = null;
            foreach (var current in refreshedDevices)
            {
                if (current.DeviceHandle == target.DeviceHandle ||
                    (!string.IsNullOrWhiteSpace(target.RawDeviceName) &&
                     string.Equals(current.RawDeviceName, target.RawDeviceName, StringComparison.OrdinalIgnoreCase)))
                {
                    match = current;
                    break;
                }
            }

            if (match is null || match.MonitorHandle != targetMonitorHandle)
            {
                return false;
            }
        }

        return true;
    }

    private static (IntPtr HMonitor, string DeviceName, string DisplayLabel, string? MonitorInterfaceId) ResolveMonitorForWindow(
        IntPtr windowHandle)
    {
        IntPtr hMonitor = MonitorFromWindow(windowHandle, MonitorDefaultToNearest);
        if (hMonitor == IntPtr.Zero)
        {
            return (IntPtr.Zero, string.Empty, string.Empty, null);
        }

        return ResolveMonitorDetails(hMonitor);
    }

    private static (IntPtr HMonitor, string DeviceName, string DisplayLabel, string? MonitorInterfaceId) ResolveMonitorDetails(
        IntPtr hMonitor)
    {
        var mi = new MONITORINFOEX
        {
            cbSize = Marshal.SizeOf<MONITORINFOEX>()
        };

        if (!GetMonitorInfoW(hMonitor, ref mi) || string.IsNullOrWhiteSpace(mi.szDevice))
        {
            return (hMonitor, string.Empty, string.Empty, null);
        }

        string deviceName = mi.szDevice.TrimEnd('\0');
        string? adapterName = FindAdapterStringForDisplay(deviceName);
        string? interfaceId = FindMonitorInterfaceId(deviceName);
        string displayLabel = FormatDisplayLabel(deviceName, adapterName);

        return (hMonitor, deviceName, displayLabel, interfaceId);
    }

    private static IntPtr FindMonitorHandleByDeviceName(string monitorDeviceName)
    {
        IntPtr matched = IntPtr.Zero;
        EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var mi = new MONITORINFOEX
                {
                    cbSize = Marshal.SizeOf<MONITORINFOEX>()
                };
                if (GetMonitorInfoW(hMonitor, ref mi) &&
                    string.Equals(mi.szDevice.TrimEnd('\0'), monitorDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    matched = hMonitor;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);

        return matched;
    }

    private static string? FindAdapterStringForDisplay(string monitorDeviceName)
    {
        var adapter = new DISPLAY_DEVICE
        {
            cb = Marshal.SizeOf<DISPLAY_DEVICE>()
        };

        for (uint i = 0; EnumDisplayDevicesW(null, i, ref adapter, 0); i++)
        {
            if (string.Equals(adapter.DeviceName.TrimEnd('\0'), monitorDeviceName, StringComparison.OrdinalIgnoreCase))
            {
                return adapter.DeviceString.TrimEnd('\0');
            }

            adapter.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
        }

        return null;
    }

    private static string? FindMonitorInterfaceId(string monitorDeviceName)
    {
        string? fallbackId = null;
        var monitor = new DISPLAY_DEVICE
        {
            cb = Marshal.SizeOf<DISPLAY_DEVICE>()
        };

        for (uint j = 0; EnumDisplayDevicesW(monitorDeviceName, j, ref monitor, EddGetDeviceInterfaceName); j++)
        {
            string id = monitor.DeviceID.TrimEnd('\0');
            if (!string.IsNullOrWhiteSpace(id))
            {
                if ((monitor.StateFlags & DisplayDeviceActive) != 0)
                {
                    return id;
                }

                fallbackId ??= id;
            }

            monitor.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
        }

        return fallbackId;
    }

    private static List<PointerDeviceEntry> EnumeratePointerDevices()
    {
        uint count = 0;
        if (!GetPointerDevices(ref count, null) || count == 0)
        {
            return [];
        }

        var devices = new POINTER_DEVICE_INFO[count];
        if (!GetPointerDevices(ref count, devices))
        {
            return [];
        }

        var result = new List<PointerDeviceEntry>((int)count);
        for (int i = 0; i < count; i++)
        {
            var info = devices[i];
            string rawName = GetRawInputDeviceName(info.device);
            result.Add(new PointerDeviceEntry(
                DeviceHandle: info.device,
                Kind: (PointerDeviceKind)info.pointerDeviceType,
                MonitorHandle: info.monitor,
                ProductName: (info.productString ?? string.Empty).TrimEnd('\0'),
                RawDeviceName: rawName));
        }

        return result;
    }

    private static string GetRawInputDeviceName(IntPtr deviceHandle)
    {
        if (deviceHandle == IntPtr.Zero)
        {
            return string.Empty;
        }

        uint charCount = 0;
        GetRawInputDeviceInfoW(deviceHandle, RidiDeviceName, IntPtr.Zero, ref charCount);
        if (charCount == 0)
        {
            return string.Empty;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)(charCount * sizeof(char)));
        try
        {
            uint copied = GetRawInputDeviceInfoW(deviceHandle, RidiDeviceName, buffer, ref charCount);
            if (copied == uint.MaxValue)
            {
                return string.Empty;
            }

            return (Marshal.PtrToStringUni(buffer) ?? string.Empty).TrimEnd('\0');
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool TrySetDisplayMapping(IntPtr deviceHandle, IntPtr monitorHandle, out int win32Error)
    {
        try
        {
            int result = NtUserSetDisplayMapping(deviceHandle, monitorHandle);
            win32Error = result != 0 ? 0 : Marshal.GetLastWin32Error();
            return result != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            int fallbackResult = User32SetDisplayMapping(deviceHandle, monitorHandle);
            win32Error = fallbackResult != 0 ? 0 : Marshal.GetLastWin32Error();
            return fallbackResult != 0;
        }
    }

    private static bool TryPersistDigimonMappings(
        IReadOnlyList<PointerDeviceEntry> targets,
        string monitorInterfaceId)
    {
        int openResult = RegCreateKeyExW(
            HkeyLocalMachine,
            DigimonRegistrySubKey,
            Reserved: 0,
            lpClass: null,
            dwOptions: 0,
            samDesired: KeySetValue | KeyWow6464Key,
            lpSecurityAttributes: IntPtr.Zero,
            out IntPtr hKey,
            out _);

        if (openResult != 0 || hKey == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            bool allWritten = true;
            uint cbData = (uint)((monitorInterfaceId.Length + 1) * sizeof(char));

            foreach (var device in targets)
            {
                if (string.IsNullOrWhiteSpace(device.RawDeviceName))
                {
                    continue;
                }

                string valueName = FormatDigimonRegistryValueName(device.RawDeviceName);
                int setResult = RegSetValueExW(
                    hKey,
                    valueName,
                    Reserved: 0,
                    dwType: RegSz,
                    lpData: monitorInterfaceId,
                    cbData: cbData);

                if (setResult != 0)
                {
                    allWritten = false;
                }
            }

            return allWritten;
        }
        finally
        {
            _ = RegCloseKey(hKey);
        }
    }

    private static void BroadcastMappingChanged()
    {
        _ = SendMessageTimeoutW(
            HwndBroadcast,
            WmSettingChange,
            UIntPtr.Zero,
            MappingChangedMessage,
            SmtoAbortIfHung,
            uTimeout: 5000,
            out _);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public uint StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct POINTER_DEVICE_INFO
    {
        public uint displayOrientation;
        public IntPtr device;
        public uint pointerDeviceType;
        public IntPtr monitor;
        public uint startingCursorId;
        public ushort maxActiveContacts;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 520)]
        public string productString;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr lprcClip,
        MonitorEnumProc lpfnEnum,
        IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(
        string? lpDevice,
        uint iDevNum,
        ref DISPLAY_DEVICE lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerDevices(
        ref uint deviceCount,
        [Out] POINTER_DEVICE_INFO[]? pointerDevices);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize);

    [DllImport("win32u.dll", EntryPoint = "NtUserSetDisplayMapping", ExactSpelling = true, SetLastError = true)]
    private static extern int NtUserSetDisplayMapping(IntPtr device, IntPtr monitor);

    [DllImport("user32.dll", EntryPoint = "#2532", SetLastError = true)]
    private static extern int User32SetDisplayMapping(IntPtr device, IntPtr monitor);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(
        IntPtr hKey,
        string lpSubKey,
        uint Reserved,
        string? lpClass,
        uint dwOptions,
        uint samDesired,
        IntPtr lpSecurityAttributes,
        out IntPtr phkResult,
        out uint lpdwDisposition);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegSetValueExW(
        IntPtr hKey,
        string lpValueName,
        uint Reserved,
        uint dwType,
        string lpData,
        uint cbData);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr hKey);
}
