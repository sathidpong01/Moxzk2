using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class CleanCompositor
{
    private const byte AlphaEdge1 = 115; // ~0.45
    private const byte AlphaEdge2 = 204; // ~0.80

    internal static SKBitmap BuildPatchBitmap(
        int width,
        int height,
        byte[] mask,
        Tensor<float> outputTensor,
        int tensorWidth,
        bool softFeather,
        Func<float, byte> channelConverter)
    {
        var alphaMap = softFeather ? ComputeFeatheredAlpha(width, height, mask) : null;
        var patch = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            if (patch.ColorType == SKColorType.Bgra8888 && outputTensor is DenseTensor<float> dense)
            {
                var plane = (outputTensor.Dimensions[2]) * tensorWidth;
                var outSpan = dense.Buffer.Span;
                var outR = outSpan[..plane];
                var outG = outSpan.Slice(plane, plane);
                var outB = outSpan.Slice(plane * 2, plane);
                var dstSpan = System.Runtime.InteropServices.MemoryMarshal.AsBytes(patch.GetPixelSpan());
                var dstRowBytes = patch.RowBytes;
                dstSpan.Clear();
                for (var y = 0; y < height; y++)
                {
                    var maskRow = mask.AsSpan(y * width, width);
                    var dstRow = dstSpan.Slice(y * dstRowBytes, width * 4);
                    var srcOffset = y * tensorWidth;
                    var alphaRow = alphaMap is null ? ReadOnlySpan<byte>.Empty : alphaMap.AsSpan(y * width, width);
                    for (var x = 0; x < width; x++)
                    {
                        if (maskRow[x] == 0) continue;
                        var si = srcOffset + x;
                        var b = channelConverter(outB[si]);
                        var g = channelConverter(outG[si]);
                        var r = channelConverter(outR[si]);
                        var a = alphaMap is null ? (byte)255 : alphaRow[x];
                        if (a == 0) continue;
                        var px = x * 4;
                        if (a == 255)
                        {
                            dstRow[px] = b;
                            dstRow[px + 1] = g;
                            dstRow[px + 2] = r;
                            dstRow[px + 3] = 255;
                        }
                        else
                        {
                            // Exact integer premultiplication for SKAlphaType.Premul to prevent seam halos.
                            dstRow[px] = (byte)((b * a + 127) / 255);
                            dstRow[px + 1] = (byte)((g * a + 127) / 255);
                            dstRow[px + 2] = (byte)((r * a + 127) / 255);
                            dstRow[px + 3] = a;
                        }
                    }
                }
            }
            else
            {
                patch.Erase(SKColors.Transparent);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var idx = y * width + x;
                    if (mask[idx] == 0) continue;
                    var a = alphaMap is null ? (byte)255 : alphaMap[idx];
                    if (a == 0) continue;
                    var r = channelConverter(outputTensor[0, 0, y, x]);
                    var g = channelConverter(outputTensor[0, 1, y, x]);
                    var b = channelConverter(outputTensor[0, 2, y, x]);
                    if (a == 255)
                        patch.SetPixel(x, y, new SKColor(r, g, b, 255));
                    else
                        patch.SetPixel(x, y, new SKColor(
                            (byte)((r * a + 127) / 255),
                            (byte)((g * a + 127) / 255),
                            (byte)((b * a + 127) / 255),
                            a));
                }
            }
            return patch;
        }
        catch
        {
            patch.Dispose();
            throw;
        }
    }

    internal static byte[] ComputeFeatheredAlpha(int width, int height, byte[] mask)
    {
        var total = width * height;
        var distIn = new byte[total];
        var queue = new Queue<int>();
        for (var i = 0; i < total; i++)
        {
            if (mask[i] == 0)
            {
                distIn[i] = 0;
                queue.Enqueue(i);
            }
            else
            {
                distIn[i] = 3;
            }
        }
        // BFS inward distance from unmasked pixels (capped at 3: 1 -> 115, 2 -> 204, >=3 -> 255).
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            var d = distIn[cur];
            if (d >= 2) continue;
            var nextD = (byte)(d + 1);
            var cx = cur % width;
            var cy = cur / width;
            var ny0 = Math.Max(0, cy - 1);
            var ny1 = Math.Min(height - 1, cy + 1);
            var nx0 = Math.Max(0, cx - 1);
            var nx1 = Math.Min(width - 1, cx + 1);
            for (var ny = ny0; ny <= ny1; ny++)
            {
                var row = ny * width;
                for (var nx = nx0; nx <= nx1; nx++)
                {
                    var ni = row + nx;
                    if (distIn[ni] > nextD)
                    {
                        distIn[ni] = nextD;
                        queue.Enqueue(ni);
                    }
                }
            }
        }
        var alpha = new byte[total];
        for (var i = 0; i < total; i++)
        {
            alpha[i] = distIn[i] switch
            {
                0 => 0,
                1 => AlphaEdge1,
                2 => AlphaEdge2,
                _ => 255
            };
        }
        return alpha;
    }
}
