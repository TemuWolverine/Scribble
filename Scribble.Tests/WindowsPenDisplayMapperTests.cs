using Scribble.Integration;
using Xunit;

namespace Scribble.Tests;

public class WindowsPenDisplayMapperTests
{
    [Fact]
    public void FormatDigimonRegistryValueName_PrefixesWith20()
    {
        const string raw = @"\\?\HID#VID_LENOVO_INC_PID_LENOVO_DRIVER_HID_0001#2&8f379a7&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";

        string formatted = WindowsPenDisplayMapper.FormatDigimonRegistryValueName(raw);

        Assert.Equal("20-" + raw, formatted);
    }

    [Fact]
    public void ExtractHidHardwarePrefix_MatchesLenovoPenAndTouchDevices()
    {
        const string penRaw = @"\\?\HID#VID_LENOVO_INC_PID_LENOVO_DRIVER_HID_0001#2&8f379a7&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        const string touchRaw = @"\\?\HID#VID_LENOVO_INC_PID_LENOVO_DRIVER_HID_0001#2&31d49309&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";

        string? penPrefix = WindowsPenDisplayMapper.ExtractHidHardwarePrefix(penRaw);
        string? touchPrefix = WindowsPenDisplayMapper.ExtractHidHardwarePrefix(touchRaw);

        Assert.Equal(@"\\?\HID#VID_LENOVO_INC_PID_LENOVO_DRIVER_HID_0001", penPrefix);
        Assert.Equal(penPrefix, touchPrefix);
    }

    [Fact]
    public void ExtractHidHardwarePrefix_StripsHidCollectionSuffix()
    {
        const string penRaw = @"\\?\HID#VID_056A&PID_5123&MI_00&Col02#7&1a2b3c4d&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        const string touchRaw = @"\\?\HID#VID_056A&PID_5123&MI_00&Col01#7&9f8e7d6c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";

        string? penPrefix = WindowsPenDisplayMapper.ExtractHidHardwarePrefix(penRaw);
        string? touchPrefix = WindowsPenDisplayMapper.ExtractHidHardwarePrefix(touchRaw);

        Assert.Equal(@"\\?\HID#VID_056A&PID_5123&MI_00", penPrefix);
        Assert.Equal(penPrefix, touchPrefix);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-hash-separator")]
    [InlineData(@"\\?\HID#")]
    public void ExtractHidHardwarePrefix_ReturnsNullForInvalidInput(string? rawDeviceName)
    {
        Assert.Null(WindowsPenDisplayMapper.ExtractHidHardwarePrefix(rawDeviceName));
    }

    [Fact]
    public void SelectTargetDevices_IncludesPenAndCompanionTouch_ExcludesUnrelatedTouchAndTouchPad()
    {
        var lenovoPen = new PointerDeviceEntry(
            new IntPtr(0x101),
            PointerDeviceKind.IntegratedPen,
            new IntPtr(0x10001),
            "Lenovo Virtual HID Device",
            @"\\?\HID#VID_LENOVO_INC_PID_LENOVO_DRIVER_HID_0001#2&8f379a7&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");

        var lenovoTouch = new PointerDeviceEntry(
            new IntPtr(0x102),
            PointerDeviceKind.Touch,
            new IntPtr(0x10001),
            "Lenovo Virtual HID Device",
            @"\\?\HID#VID_LENOVO_INC_PID_LENOVO_DRIVER_HID_0001#2&31d49309&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");

        var unrelatedTouch = new PointerDeviceEntry(
            new IntPtr(0x103),
            PointerDeviceKind.Touch,
            new IntPtr(0x10001),
            "Built-in Touchscreen",
            @"\\?\HID#VID_04F3&PID_2A1B&Col01#6&1234567&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");

        var touchpad = new PointerDeviceEntry(
            new IntPtr(0x104),
            PointerDeviceKind.TouchPad,
            new IntPtr(0x10001),
            "Precision Touchpad",
            @"\\?\HID#VID_LENOVO_INC_PID_LENOVO_DRIVER_HID_0001#2&9999999&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");

        var selected = WindowsPenDisplayMapper.SelectTargetDevices(
            [unrelatedTouch, touchpad, lenovoTouch, lenovoPen]);

        Assert.Equal(2, selected.Count);
        Assert.Same(lenovoPen, selected[0]);
        Assert.Same(lenovoTouch, selected[1]);
    }

    [Fact]
    public void SelectTargetDevices_ReturnsEmptyWhenNoPenDevicePresent()
    {
        var touchOnly = new PointerDeviceEntry(
            new IntPtr(0x201),
            PointerDeviceKind.Touch,
            new IntPtr(0x10001),
            "Touchscreen",
            @"\\?\HID#VID_04F3&PID_2A1B#6&1234567&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");

        var selected = WindowsPenDisplayMapper.SelectTargetDevices([touchOnly]);

        Assert.Empty(selected);
    }

    [Fact]
    public void FormatDisplayLabel_StripsDevicePrefixAndIncludesAdapter()
    {
        Assert.Equal(
            "DISPLAY43 (Lenovo Graphics Adapter)",
            WindowsPenDisplayMapper.FormatDisplayLabel(@"\\.\DISPLAY43", "Lenovo Graphics Adapter"));
        Assert.Equal(
            "DISPLAY1",
            WindowsPenDisplayMapper.FormatDisplayLabel(@"\\.\DISPLAY1", null));
    }

    [Fact]
    public void TryParseHelperArguments_ParsesValidFlagsAndRejectsIncompleteArgs()
    {
        bool ok = WindowsPenDisplayMapper.TryParseHelperArguments(
            ["--map-pen-display", @"\\.\DISPLAY43", "--result-file", @"C:\Temp\out.json"],
            out string? displayName,
            out string? resultPath);

        Assert.True(ok);
        Assert.Equal(@"\\.\DISPLAY43", displayName);
        Assert.Equal(@"C:\Temp\out.json", resultPath);

        Assert.False(WindowsPenDisplayMapper.TryParseHelperArguments(
            ["--map-pen-display", @"\\.\DISPLAY43"],
            out _,
            out _));

        Assert.False(WindowsPenDisplayMapper.TryParseHelperArguments(
            [],
            out _,
            out _));
    }

    [Fact]
    public void BuildElevatedHelperStartInfo_UsesRunAsDirectlyForExeAndPrependsDllForDotnetHost()
    {
        var exeInfo = WindowsPenDisplayMapper.BuildElevatedHelperStartInfo(
            @"C:\Apps\Scribble\Scribble.Desktop.exe",
            @"C:\Apps\Scribble\Scribble.Desktop.dll",
            @"\\.\DISPLAY43",
            @"C:\Temp\res.json");

        Assert.True(exeInfo.UseShellExecute);
        Assert.Equal("runas", exeInfo.Verb);
        Assert.Equal(@"C:\Apps\Scribble\Scribble.Desktop.exe", exeInfo.FileName);
        Assert.Equal(@"--map-pen-display ""\\.\DISPLAY43"" --result-file ""C:\Temp\res.json""", exeInfo.Arguments);

        var dotnetInfo = WindowsPenDisplayMapper.BuildElevatedHelperStartInfo(
            @"C:\Program Files\dotnet\dotnet.exe",
            @"D:\Source\Scribble\Scribble.Desktop\bin\Debug\net11.0-windows\Scribble.Desktop.dll",
            @"\\.\DISPLAY43",
            @"C:\Temp\res.json");

        Assert.True(dotnetInfo.UseShellExecute);
        Assert.Equal("runas", dotnetInfo.Verb);
        Assert.Equal(
            @"""D:\Source\Scribble\Scribble.Desktop\bin\Debug\net11.0-windows\Scribble.Desktop.dll"" --map-pen-display ""\\.\DISPLAY43"" --result-file ""C:\Temp\res.json""",
            dotnetInfo.Arguments);
    }

    [Fact]
    public void ResultSerialization_RoundTripsAllFields()
    {
        var original = new PenDisplayMappingResult(
            Success: true,
            DisplayName: "DISPLAY43 (Lenovo Graphics Adapter)",
            MonitorInterfaceId: @"\\?\DISPLAY#Default_Monitor#2&21acef4b&0&UID256#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}",
            MappedPenCount: 1,
            MappedTouchCount: 1,
            RequiresElevation: false,
            RegistryPersisted: true,
            Error: null);

        string json = WindowsPenDisplayMapper.SerializeResult(original);
        var roundTripped = WindowsPenDisplayMapper.DeserializeResult(json);

        Assert.Equal(original, roundTripped);
    }
}
