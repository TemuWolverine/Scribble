using Scribble.Export;
using Scribble.Integration;
using Scribble.Models;
using Scribble.Processing;
using Scribble.Serialization;
using Xunit;

namespace Scribble.Tests;

public class FusionExporterAndTimelineTests
{
    [Fact]
    public void ToFusionCoordinates_FlipsYAndCentersOrigin()
    {
        var topLeft = FusionSettingExporter.ToFusionCoordinates(0, 0, 1920, 1080);
        Assert.Equal(-0.5, topLeft.X, 5);
        Assert.Equal(0.5, topLeft.Y, 5);

        var center = FusionSettingExporter.ToFusionCoordinates(960, 540, 1920, 1080);
        Assert.Equal(0.0, center.X, 5);
        Assert.Equal(0.0, center.Y, 5);

        var bottomRight = FusionSettingExporter.ToFusionCoordinates(1920, 1080, 1920, 1080);
        Assert.Equal(0.5, bottomRight.X, 5);
        Assert.Equal(-0.5, bottomRight.Y, 5);
    }

    [Fact]
    public void CompressIdleGaps_ShiftsFirstStrokeToZeroAndCapsLongPauses()
    {
        var s1 = new Stroke
        {
            Points =
            [
                new StrokePoint(10, 10, 0.5f, 1000),
                new StrokePoint(50, 50, 0.5f, 1500)
            ]
        };
        var s2 = new Stroke
        {
            Points =
            [
                new StrokePoint(100, 100, 0.8f, 6500), // 5000ms gap
                new StrokePoint(200, 200, 0.8f, 7000)
            ]
        };

        var compressed = StrokeSmoother.CompressIdleGaps([s1, s2], maxGapMs: 400);

        Assert.Equal(2, compressed.Count);
        Assert.Equal(0, compressed[0].StartTimeMs, 3);
        Assert.Equal(500, compressed[0].EndTimeMs, 3);
        Assert.Equal(900, compressed[1].StartTimeMs, 3);
        Assert.Equal(1400, compressed[1].EndTimeMs, 3);
    }

    [Fact]
    public void WriteOnTimeline_InterpolatesPartialStrokeAtTimestamp()
    {
        var stroke = new Stroke
        {
            Points =
            [
                new StrokePoint(0, 0, 0.2f, 0),
                new StrokePoint(100, 200, 0.8f, 1000)
            ]
        };

        var half = WriteOnTimeline.GetVisiblePointsAtTime(stroke, 500);
        Assert.Equal(2, half.Count);
        Assert.Equal(50, half[1].X, 3);
        Assert.Equal(100, half[1].Y, 3);
        Assert.Equal(0.5f, half[1].Pressure, 3);
    }

    [Fact]
    public void FusionExporter_ProducesBalancedBracesAndWriteLengthKeyframes()
    {
        var doc = new DrawingDocument
        {
            Width = 1920,
            Height = 1080,
            FrameRate = 30
        };
        doc.Strokes.Add(new Stroke
        {
            Color = StrokeColor.Red,
            BaseWidth = 8,
            Points =
            [
                new StrokePoint(100, 100, 0.6f, 0),
                new StrokePoint(500, 300, 0.8f, 500),
                new StrokePoint(900, 200, 0.7f, 1000)
            ]
        });

        string lua = FusionSettingExporter.Export(doc);

        Assert.Contains("ScribbleAnimation = GroupOperator", lua);
        Assert.Contains("TopLeftAlpha = Input { Value = 0, }", lua);
        Assert.Contains("StrokeMask_1 = PolylineMask", lua);
        Assert.Contains("WriteLengthSpline_1 = BezierSpline", lua);
        Assert.Contains("StrokeBlendSpline_1 = BezierSpline", lua);
        Assert.Contains("Blend = Input { SourceOp = \"StrokeBlendSpline_1\", Source = \"Value\", }", lua);
        Assert.Contains("[0] = { 0, Flags = { Linear = true } }", lua);
        Assert.Contains("[30] = { 1, Flags = { Linear = true } }", lua);

        int openBraces = lua.Count(c => c == '{');
        int closeBraces = lua.Count(c => c == '}');
        Assert.Equal(openBraces, closeBraces);
    }

    [Fact]
    public void DocumentSerializer_RoundTripsDocument()
    {
        var doc = new DrawingDocument { Width = 3840, Height = 2160, FrameRate = 60 };
        doc.Strokes.Add(new Stroke
        {
            Color = StrokeColor.Blue,
            BaseWidth = 12,
            Points = [new StrokePoint(10, 20, 0.75f, 123.4)]
        });

        string json = DocumentSerializer.Serialize(doc);
        var restored = DocumentSerializer.Deserialize(json);

        Assert.NotNull(restored);
        Assert.Equal(3840, restored!.Width);
        Assert.Equal(60, restored.FrameRate);
        Assert.Single(restored.Strokes);
        Assert.Equal(StrokeColor.Blue, restored.Strokes[0].Color);
    }

    [Fact]
    public void AppSettings_RoundTripsCustomPalette()
    {
        var settings = new AppSettings
        {
            PaletteColors = ["#FF112233", "#FF445566"]
        };

        string json = settings.ToJson();
        var loaded = AppSettings.FromJson(json);

        Assert.Equal(2, loaded.PaletteColors.Count);
        Assert.Equal("#FF112233", loaded.PaletteColors[0]);
        Assert.Equal("#FF445566", loaded.PaletteColors[1]);
    }

    [Fact]
    public void FusionExporter_SpeedMultiplierScalesKeyframes()
    {
        var doc = new DrawingDocument
        {
            Width = 1920,
            Height = 1080,
            FrameRate = 30
        };
        doc.Strokes.Add(new Stroke
        {
            Color = StrokeColor.White,
            BaseWidth = 6,
            Points =
            [
                new StrokePoint(100, 100, 0.5f, 0),
                new StrokePoint(500, 500, 0.5f, 2000)
            ]
        });

        string lua = FusionSettingExporter.Export(doc, new FusionExportOptions(SpeedMultiplier: 2.0));

        // 2000ms at 30fps = 60 frames; at 2x speed = 30 frames
        Assert.Contains("[0] = { 0, Flags = { Linear = true } }", lua);
        Assert.Contains("[30] = { 1, Flags = { Linear = true } }", lua);
    }

    [Fact]
    public void DaVinciResolveFrameGrabber_ComputesFrameOffsetFromTimecode()
    {
        Assert.Equal(4546, DaVinciResolveFrameGrabber.TimecodeToFrames("00:03:01:21", 25.0));
        Assert.Equal(4546, DaVinciResolveFrameGrabber.ComputeFrameOffset("00:03:01:21", "00:00:00:00", 25.0));
        Assert.Equal(150, DaVinciResolveFrameGrabber.ComputeFrameOffset("01:00:05;00", "01:00:00:00", 29.97));
        Assert.Equal(0, DaVinciResolveFrameGrabber.ComputeFrameOffset("00:00:00:00", "01:00:00:00", 24.0));
    }

    [Fact]
    public void DaVinciResolveFrameGrabber_BuildPythonGrabScriptIncludesExpectedApis()
    {
        string script = DaVinciResolveFrameGrabber.BuildPythonGrabScript();

        Assert.Contains("DaVinciResolveScript", script);
        Assert.Contains("ExportCurrentFrameAsStill", script);
        Assert.Contains("ExportFrame", script);
        Assert.Contains("GetCurrentTimecode", script);
        Assert.Contains("GetSetting", script);
        Assert.Contains("\"fps\"", script);
        Assert.Contains(DaVinciResolveFrameGrabber.ResultMarker, script);
    }

    [Fact]
    public void DaVinciResolveFrameGrabber_ParseScriptResponseHandlesSuccessAndError()
    {
        byte[] samplePng = [0x89, 0x50, 0x4E, 0x47];
        string okStdout = $"debug line\n{DaVinciResolveFrameGrabber.ResultMarker}{{\"success\":true,\"project\":\"Demo\",\"timeline\":\"Main\",\"timecode\":\"00:03:01:21\",\"width\":3840,\"height\":2160,\"fps\":23.976,\"error\":null}}";

        var okResult = DaVinciResolveFrameGrabber.ParseScriptResponse(okStdout, string.Empty, samplePng);
        Assert.True(okResult.Success);
        Assert.Equal("Demo", okResult.ProjectName);
        Assert.Equal("Main", okResult.TimelineName);
        Assert.Equal("00:03:01:21", okResult.Timecode);
        Assert.Equal(3840, okResult.Width);
        Assert.Equal(2160, okResult.Height);
        Assert.Equal(23.976, okResult.FrameRate, 5);
        Assert.Equal(samplePng, okResult.ImageBytes);

        string stringFpsStdout = $"{DaVinciResolveFrameGrabber.ResultMarker}{{\"success\":true,\"width\":1920,\"height\":1080,\"fps\":\"29.97\"}}";
        var stringFpsResult = DaVinciResolveFrameGrabber.ParseScriptResponse(stringFpsStdout, string.Empty, samplePng);
        Assert.True(stringFpsResult.Success);
        Assert.Equal(29.97, stringFpsResult.FrameRate, 5);

        string missingFpsStdout = $"{DaVinciResolveFrameGrabber.ResultMarker}{{\"success\":true,\"width\":1920,\"height\":1080}}";
        var missingFpsResult = DaVinciResolveFrameGrabber.ParseScriptResponse(missingFpsStdout, string.Empty, samplePng);
        Assert.True(missingFpsResult.Success);
        Assert.Equal(0.0, missingFpsResult.FrameRate, 5);

        var missingBytesResult = DaVinciResolveFrameGrabber.ParseScriptResponse(okStdout, string.Empty, null);
        Assert.False(missingBytesResult.Success);
        Assert.NotNull(missingBytesResult.Error);

        string errStdout = $"{DaVinciResolveFrameGrabber.ResultMarker}{{\"success\":false,\"error\":\"No timeline is currently open in DaVinci Resolve.\"}}";
        var errResult = DaVinciResolveFrameGrabber.ParseScriptResponse(errStdout, string.Empty, null);
        Assert.False(errResult.Success);
        Assert.Equal("No timeline is currently open in DaVinci Resolve.", errResult.Error);
    }

    [Fact]
    public void FusionExporter_ExportCompositionWrapsGroupWithMediaOutAndGlobalRange()
    {
        var doc = new DrawingDocument
        {
            Width = 1920,
            Height = 1080,
            FrameRate = 25
        };
        doc.Strokes.Add(new Stroke
        {
            Color = StrokeColor.Red,
            BaseWidth = 8,
            Points =
            [
                new StrokePoint(100, 100, 0.6f, 0),
                new StrokePoint(500, 300, 0.8f, 6000)
            ]
        });

        int requiredFrames = FusionSettingExporter.CalculateRequiredFrames(doc);
        // 6000ms @ 25fps = endFrame 150 -> 151 total frames (0..150 inclusive)
        Assert.Equal(151, requiredFrames);

        string comp = FusionSettingExporter.ExportComposition(doc);

        Assert.StartsWith("Composition {", comp);
        Assert.Contains("RenderRange = { 0, 150 }", comp);
        Assert.Contains("GlobalRange = { 0, 150 }", comp);
        Assert.Contains("MediaOut1 = Saver", comp);
        Assert.Contains("SourceOp = \"StrokeMerge_1\"", comp);
        Assert.Contains("ScribbleAnimation = GroupOperator", comp);
        Assert.Contains("GlobalOut = Input { Value = 150, }", comp);

        int openBraces = comp.Count(c => c == '{');
        int closeBraces = comp.Count(c => c == '}');
        Assert.Equal(openBraces, closeBraces);
    }

    [Fact]
    public void DaVinciResolveFrameGrabber_BuildPythonInjectScriptAndParseResponse()
    {
        Assert.Equal("00:02:33:09", DaVinciResolveFrameGrabber.FramesToTimecode(3834, 25.0));
        Assert.Equal(-78, DaVinciResolveFrameGrabber.ComputeRightOffsetForDuration(125, 0, 203));
        Assert.Equal(-48, DaVinciResolveFrameGrabber.ComputeRightOffsetForDuration(125, 0, 173));
        Assert.Equal(85, DaVinciResolveFrameGrabber.ComputeRightOffsetForDuration(125, 0, 40));
        Assert.Equal(0, DaVinciResolveFrameGrabber.ComputeRightOffsetForDuration(125, 0, 125));

        Assert.Equal([40], DaVinciResolveFrameGrabber.ComputeFusionClipChunkDurations(40, 125));
        Assert.Equal([125], DaVinciResolveFrameGrabber.ComputeFusionClipChunkDurations(125, 125));
        Assert.Equal([124, 2], DaVinciResolveFrameGrabber.ComputeFusionClipChunkDurations(126, 125));
        Assert.Equal([125, 111], DaVinciResolveFrameGrabber.ComputeFusionClipChunkDurations(236, 125));
        Assert.Equal([125, 125], DaVinciResolveFrameGrabber.ComputeFusionClipChunkDurations(250, 125));
        Assert.Equal([125, 125, 50], DaVinciResolveFrameGrabber.ComputeFusionClipChunkDurations(300, 125));
        Assert.Equal([1], DaVinciResolveFrameGrabber.ComputeFusionClipChunkDurations(1, 125));

        string script = DaVinciResolveFrameGrabber.BuildPythonInjectScript();
        Assert.Contains("InsertFusionCompositionIntoTimeline", script);
        Assert.Contains("CreateFusionClip", script);
        Assert.Contains("ImportFusionComp", script);
        Assert.Contains("GetCurrentVideoItem", script);
        Assert.Contains("SetPosition", script);
        Assert.Contains("SetRightOffset", script);
        Assert.Contains("GetRightOffset", script);
        Assert.Contains("compute_chunk_durations", script);
        Assert.Contains("AddTrack", script);

        string okStdout = $"{DaVinciResolveFrameGrabber.ResultMarker}{{\"success\":true,\"project\":\"Demo\",\"timeline\":\"Main\",\"timecode\":\"00:02:33:09\",\"trackIndex\":2,\"startFrame\":3834,\"duration\":125,\"error\":null}}";
        var okResult = DaVinciResolveFrameGrabber.ParseInjectResponse(okStdout, string.Empty);
        Assert.True(okResult.Success);
        Assert.Equal("Demo", okResult.ProjectName);
        Assert.Equal("Main", okResult.TimelineName);
        Assert.Equal("00:02:33:09", okResult.Timecode);
        Assert.Equal(2, okResult.TrackIndex);
        Assert.Equal(3834, okResult.StartFrame);
        Assert.Equal(125, okResult.DurationFrames);

        string errStdout = $"{DaVinciResolveFrameGrabber.ResultMarker}{{\"success\":false,\"error\":\"No timeline is currently open in DaVinci Resolve.\"}}";
        var errResult = DaVinciResolveFrameGrabber.ParseInjectResponse(errStdout, string.Empty);
        Assert.False(errResult.Success);
        Assert.Equal("No timeline is currently open in DaVinci Resolve.", errResult.Error);
    }

    [Fact]
    public void OneEuroStrokeFilter_ReducesLowSpeedJitterAndPreservesHighSpeedPath()
    {
        var filter = new OneEuroStrokeFilter(smoothingLevel: 0.6);
        var bypass = new OneEuroStrokeFilter(smoothingLevel: 0.0);

        double rawSqErr = 0;
        double filteredSqErr = 0;
        int sampleCount = 40;

        for (int i = 0; i < sampleCount; i++)
        {
            double jitter = i == 0 ? 0.0 : (i % 2 == 0 ? 2.0 : -2.0);
            var raw = new StrokePoint(i * 1.0, 100.0 + jitter, 0.6f, i * 16.0);

            Assert.Equal(raw, bypass.Filter(raw));

            var filtered = filter.Filter(raw);
            if (i > 0)
            {
                rawSqErr += jitter * jitter;
                double err = filtered.Y - 100.0;
                filteredSqErr += err * err;
            }
        }

        double rawRms = Math.Sqrt(rawSqErr / (sampleCount - 1));
        double filteredRms = Math.Sqrt(filteredSqErr / (sampleCount - 1));
        Assert.True(filteredRms < rawRms * 0.5, $"Expected filtered RMS ({filteredRms:0.###}) < 50% of raw RMS ({rawRms:0.###}).");

        // Verify fast motion tracks closely without shrinking the path
        var fastFilter = new OneEuroStrokeFilter(smoothingLevel: 0.5);
        StrokePoint lastFast = default;
        for (int i = 0; i < 20; i++)
        {
            lastFast = fastFilter.Filter(new StrokePoint(i * 25.0, 50.0, 0.7f, i * 8.0));
        }
        Assert.InRange(lastFast.X, 450.0, 475.0);
    }

    [Fact]
    public void StrokeSmoother_SmoothStroke_PreservesEndpointsAndSharpRightAngleCorner()
    {
        var pts = new List<StrokePoint>
        {
            new(0, 0, 0.5f, 0),
            new(25, 0, 0.6f, 20),
            new(50, 0, 0.6f, 40),
            new(75, 0, 0.6f, 60),
            new(100, 0, 0.6f, 80),
            new(100, 25, 0.6f, 100),
            new(100, 50, 0.6f, 120),
            new(100, 75, 0.6f, 140),
            new(100, 100, 0.5f, 160)
        };

        var smoothed = StrokeSmoother.SmoothStroke(pts, smoothingLevel: 0.7);

        Assert.True(smoothed.Count >= pts.Count);
        Assert.Equal(0.0, smoothed[0].X, 5);
        Assert.Equal(0.0, smoothed[0].Y, 5);
        Assert.Equal(100.0, smoothed[^1].X, 5);
        Assert.Equal(100.0, smoothed[^1].Y, 5);

        Assert.Contains(smoothed, p => Math.Abs(p.X - 100.0) < 1e-6 && Math.Abs(p.Y - 0.0) < 1e-6);

        for (int i = 1; i < smoothed.Count; i++)
        {
            Assert.True(smoothed[i].TimestampMs >= smoothed[i - 1].TimestampMs);
        }
    }

    [Fact]
    public void StrokeSmoother_FitBezierCurve_ClampsHandlesOnUnevenChords()
    {
        var points = new (double X, double Y)[]
        {
            (0, 0),
            (100, 0),
            (101, 1),
            (101, 2)
        };

        var vertices = StrokeSmoother.FitBezierCurve(points);
        Assert.Equal(points.Length, vertices.Count);

        for (int i = 0; i < vertices.Count; i++)
        {
            var v = vertices[i];
            if (i > 0)
            {
                double prevChord = Math.Sqrt(
                    Math.Pow(points[i].X - points[i - 1].X, 2) +
                    Math.Pow(points[i].Y - points[i - 1].Y, 2));
                double leftLen = Math.Sqrt(v.LeftHandleX * v.LeftHandleX + v.LeftHandleY * v.LeftHandleY);
                Assert.True(leftLen <= prevChord / 3.0 + 1e-6, $"Vertex {i} left handle {leftLen} exceeded {prevChord / 3.0}.");
            }
            else
            {
                Assert.Equal(0.0, v.LeftHandleX, 6);
                Assert.Equal(0.0, v.LeftHandleY, 6);
            }

            if (i < vertices.Count - 1)
            {
                double nextChord = Math.Sqrt(
                    Math.Pow(points[i + 1].X - points[i].X, 2) +
                    Math.Pow(points[i + 1].Y - points[i].Y, 2));
                double rightLen = Math.Sqrt(v.RightHandleX * v.RightHandleX + v.RightHandleY * v.RightHandleY);
                Assert.True(rightLen <= nextChord / 3.0 + 1e-6, $"Vertex {i} right handle {rightLen} exceeded {nextChord / 3.0}.");
            }
            else
            {
                Assert.Equal(0.0, v.RightHandleX, 6);
                Assert.Equal(0.0, v.RightHandleY, 6);
            }
        }
    }

    [Fact]
    public void AppSettings_RoundTripsSmoothingLevel()
    {
        var settings = new AppSettings
        {
            SmoothingLevel = 0.75
        };

        string json = settings.ToJson();
        var loaded = AppSettings.FromJson(json);

        Assert.Equal(0.75, loaded.SmoothingLevel, 5);
    }

    [Fact]
    public void WriteOnTimeline_TimeMsToFrame_SupportsFractionalFrameRates()
    {
        Assert.Equal(24, WriteOnTimeline.TimeMsToFrame(1000.0, 23.976));
        Assert.Equal(2398, WriteOnTimeline.TimeMsToFrame(100000.0, 23.976));
        Assert.Equal(300, WriteOnTimeline.TimeMsToFrame(10000.0, 29.97));
        Assert.Equal(5994, WriteOnTimeline.TimeMsToFrame(100000.0, 59.94));

        Assert.Throws<ArgumentOutOfRangeException>(() => WriteOnTimeline.TimeMsToFrame(1000.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteOnTimeline.TimeMsToFrame(1000.0, -24.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteOnTimeline.TimeMsToFrame(1000.0, double.NaN));
    }

    [Fact]
    public void FrameRateOption_FromValue_SnapsStandardRatesAndPreservesCustomFractionalRates()
    {
        Assert.Equal(FrameRateOption.Fps23976, FrameRateOption.FromValue(23.976023976));
        Assert.Equal(FrameRateOption.Fps2997, FrameRateOption.FromValue(29.97002997));
        Assert.Equal(FrameRateOption.Fps5994, FrameRateOption.FromValue(59.94005994));

        var fps25 = FrameRateOption.FromValue(25.0);
        Assert.Equal(FrameRateOption.Fps25, fps25);
        Assert.Equal("25", fps25.Label);

        var customFractional = FrameRateOption.FromValue(47.952);
        Assert.Equal(47.952, customFractional.Value, 5);
        Assert.Equal("47.952", customFractional.Label);

        var customHigh = FrameRateOption.FromValue(120.0);
        Assert.Equal(120.0, customHigh.Value, 5);
        Assert.Equal("120", customHigh.Label);
    }

    [Fact]
    public void CanvasPreset_CreateForResolution_MatchesBuiltInAndCreatesCustom()
    {
        Assert.Equal(CanvasPreset.Hd1080p, CanvasPreset.CreateForResolution(1920, 1080));
        Assert.Equal(CanvasPreset.Uhd4K, CanvasPreset.CreateForResolution(3840, 2160));

        var custom = CanvasPreset.CreateForResolution(2560, 1440);
        Assert.Equal("2560x1440", custom.Name);
        Assert.Equal(2560, custom.Width);
        Assert.Equal(1440, custom.Height);
    }

    [Fact]
    public void DocumentSerializer_RoundTripsFractionalAndLegacyIntegerFrameRates()
    {
        var doc = new DrawingDocument
        {
            Width = 2560,
            Height = 1440,
            FrameRate = 23.976
        };

        string json = DocumentSerializer.Serialize(doc);
        var restored = DocumentSerializer.Deserialize(json);

        Assert.NotNull(restored);
        Assert.Equal(23.976, restored!.FrameRate, 5);
        Assert.Equal(2560, restored.Width);
        Assert.Equal(1440, restored.Height);

        const string legacyJson = """{"Width":1920,"Height":1080,"FrameRate":30,"Strokes":[]}""";
        var legacyRestored = DocumentSerializer.Deserialize(legacyJson);
        Assert.NotNull(legacyRestored);
        Assert.Equal(30.0, legacyRestored!.FrameRate, 5);
    }

    [Fact]
    public void FusionExporter_ExportsFractionalFrameRateKeyframesAndRequiredFrames()
    {
        var doc = new DrawingDocument
        {
            Width = 1920,
            Height = 1080,
            FrameRate = 29.97
        };
        doc.Strokes.Add(new Stroke
        {
            Color = StrokeColor.White,
            BaseWidth = 6,
            Points =
            [
                new StrokePoint(100, 100, 0.5f, 0),
                new StrokePoint(500, 500, 0.5f, 10000)
            ]
        });

        string lua = FusionSettingExporter.Export(doc);
        // 10000ms at 29.97fps = 299.7 -> rounds to frame 300
        Assert.Contains("[0] = { 0, Flags = { Linear = true } }", lua);
        Assert.Contains("[300] = { 1, Flags = { Linear = true } }", lua);

        // 300 end frame -> 301 total frames (0..300 inclusive)
        Assert.Equal(301, FusionSettingExporter.CalculateRequiredFrames(doc));

        var longDoc = new DrawingDocument
        {
            Width = 1920,
            Height = 1080,
            FrameRate = 29.97
        };
        longDoc.Strokes.Add(new Stroke
        {
            Color = StrokeColor.White,
            BaseWidth = 6,
            Points =
            [
                new StrokePoint(100, 100, 0.5f, 0),
                new StrokePoint(500, 500, 0.5f, 100000)
            ]
        });

        string longLua = FusionSettingExporter.Export(longDoc);
        // 100000ms at 29.97fps = 2997 frames -> 2998 total frames (0..2997 inclusive)
        Assert.Contains("[2997] = { 1, Flags = { Linear = true } }", longLua);
        Assert.Equal(2998, FusionSettingExporter.CalculateRequiredFrames(longDoc));
    }

    [Fact]
    public void FusionExporter_CalculateRequiredFrames_MatchesShortAnimationExactLength()
    {
        var doc = new DrawingDocument
        {
            Width = 1920,
            Height = 1080,
            FrameRate = 25.0
        };
        doc.Strokes.Add(new Stroke
        {
            Color = StrokeColor.White,
            BaseWidth = 6,
            Points =
            [
                new StrokePoint(100, 100, 0.5f, 0),
                new StrokePoint(500, 500, 0.5f, 1500)
            ]
        });

        // 1500ms @ 25fps = 37.5 -> endFrame 38 -> 39 frames (0..38 inclusive)
        Assert.Equal(39, FusionSettingExporter.CalculateRequiredFrames(doc));
        string comp = FusionSettingExporter.ExportComposition(doc);
        Assert.Contains("RenderRange = { 0, 38 }", comp);
        Assert.Contains("GlobalRange = { 0, 38 }", comp);
        Assert.Contains("GlobalOut = Input { Value = 38, }", comp);

        // At 2x speed: 750ms @ 25fps = 18.75 -> endFrame 19 -> 20 frames (0..19 inclusive)
        Assert.Equal(20, FusionSettingExporter.CalculateRequiredFrames(doc, new FusionExportOptions(SpeedMultiplier: 2.0)));
    }
}
