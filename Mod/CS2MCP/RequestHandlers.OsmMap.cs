using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Game.Net;
using SkiaSharp;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private static readonly Lazy<IntPtr> s_MapRenderingLibrary =
            new Lazy<IntPtr>(() => LoadMapRenderingLibrary(airimayor.Mod.InstallDirectory));

        private BridgeResponse RenderCityMap(BridgeRequest request)
        {
            if (!TryGetOsmBounds(request, out float4 bounds, out BridgeResponse error)) return error;
            OsmDocument map = ReadOsmDocument(bounds, new Dictionary<int, EdgeGeometry>());
            CityOsmFile.MarkMap(map);
            OsmTerrainHeightfield? heightfield = ReadOsmSurface(map, bounds);
            _ = Task.Run(() => CompleteCityMap(request, map, bounds, heightfield));
            return null;
        }

        private static void CompleteCityMap(BridgeRequest request, OsmDocument map, float4 bounds, OsmTerrainHeightfield? heightfield)
        {
            try
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                _ = s_MapRenderingLibrary.Value;
                byte[] png = CityOsmRaster.Render(map, bounds, heightfield);
                request.CancellationToken.ThrowIfCancellationRequested();
                var files = new Dictionary<string, byte[]> { ["map.osm"] = Encoding.UTF8.GetBytes(map.Write()) };
                if (heightfield is OsmTerrainHeightfield grid)
                    files.Add("terrain.json", EncodeTerrain(grid));
                BridgeResponse response = BridgeResponse.Png(png, CityMapPreview(png));
                response.Files = files;
                request.Complete(response);
            }
            catch (OperationCanceledException)
            {
                request.Complete(BridgeResponse.Error(BridgeErrorKind.Conflict, "The map request was cancelled."));
            }
            catch (Exception exception)
            {
                airimayor.Mod.log.Warn(exception, "The city map could not be drawn.");
                request.Complete(BridgeResponse.Error(BridgeErrorKind.Internal, "The city map could not be drawn. " + exception.Message));
            }
        }

        private static IntPtr LoadMapRenderingLibrary(string installDirectory)
        {
            string libraryPath = Path.Combine(installDirectory, "x64", "libSkiaSharp.dll");
            IntPtr library = LoadLibraryW(libraryPath);
            if (library == IntPtr.Zero)
                throw new InvalidOperationException("The installed map renderer could not be loaded.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            return library;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string fileName);

        private static byte[] EncodeTerrain(OsmTerrainHeightfield grid)
        {
            var layout = new
            {
                xMin = grid.XMin, zMin = grid.ZMin, xMax = grid.XMax, zMax = grid.ZMax,
                columns = grid.Columns, rows = grid.Rows, xStep = grid.XStep, zStep = grid.ZStep,
                sampleOrder = grid.SampleOrder, unit = "city meters",
            };
            return BridgeResponse.Json(new { layout, heights = grid.Heights }).Body;
        }

        private static byte[] CityMapPreview(byte[] png)
        {
            using var image = SKImage.FromEncodedData(png);
            float ratio = Math.Min(1f, 480f / Math.Max(image.Width, image.Height));
            var info = new SKImageInfo(Math.Max(1, (int)Math.Round(image.Width * ratio)),
                Math.Max(1, (int)Math.Round(image.Height * ratio)));
            using var surface = SKSurface.Create(info);
            surface.Canvas.DrawImage(image, SKRect.Create(info.Width, info.Height),
                new SKSamplingOptions(SKFilterMode.Linear));
            using var preview = surface.Snapshot();
            using var jpeg = preview.Encode(SKEncodedImageFormat.Jpeg, 85);
            return jpeg.ToArray();
        }
    }
}
