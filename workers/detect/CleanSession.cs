using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;

internal static class CleanSession
{
    public static async Task<int> RunAsync(string directory, int version, JsonSerializerOptions json, bool preferGpu)
    {
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            return 2;

        CleanGpu.Begin(preferGpu);
        using var parent = new CancellationTokenSource();
        var requests = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
        {
            SingleReader = true, SingleWriter = true
        });
        using var output = Console.OpenStandardOutput();
        await output.WriteAsync("MZC1"u8.ToArray());
        await output.FlushAsync();
        _ = Task.Run(() => ReceiveAsync(requests.Writer, parent));

        try
        {
            await foreach (var job in requests.Reader.ReadAllAsync(parent.Token))
            {
                var root = Path.Combine(directory, job);
                var input = Path.Combine(root, "request.json");
                var reply = Path.Combine(root, "reply.json");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
                timeout.CancelAfter(TimeSpan.FromMinutes(60));
                var status = await ProcessAsync(input, Path.Combine(root, "artwork"), reply, version, json, timeout.Token);
                await output.WriteAsync(new[] { status }, parent.Token);
                await output.FlushAsync(parent.Token);
            }
        }
        catch (OperationCanceledException) when (parent.IsCancellationRequested) { }
        catch (IOException) { parent.Cancel(); }
        finally { CleanGpu.End(); }
        return 0;
    }

    public static async Task<byte> ProcessAsync(string input, string artwork, string reply,
        int version, JsonSerializerOptions json, CancellationToken token)
    {
        try
        {
            await using var stream = File.OpenRead(input);
            if (stream.Length is < 1 or > 128 * 1024)
                throw new CleanException("ขนาดคำขอลบข้อความไม่ถูกต้อง");
            var request = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(request, token);
            await CleanWork.RunAsync(request, input, artwork, reply, version, json, token);
            return (byte)'0';
        }
        catch (Exception error)
        {
            var message = error switch
            {
                CleanException or CleanSetupException or DetectionException => error.Message,
                HttpRequestException => "ดาวน์โหลดโมเดลไม่สำเร็จ · ตรวจการเชื่อมต่อแล้วลองใหม่",
                OperationCanceledException => "หยุดเตรียมงานลบข้อความแล้ว",
                _ => $"ตัวประมวลผลทำงานไม่สำเร็จ ({error.GetType().Name})"
            };
            var payload = error is CleanSetupException
                ? JsonSerializer.SerializeToUtf8Bytes(new { Version = version, Error = message, ErrorCode = "clean_setup_required" }, json)
                : JsonSerializer.SerializeToUtf8Bytes(new { Version = version, Error = message }, json);
            await File.WriteAllBytesAsync(reply, payload);
            return (byte)'1';
        }
    }

    private static async Task ReceiveAsync(ChannelWriter<string> requests, CancellationTokenSource parent)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            var frame = new byte[23];
            while (true)
            {
                await input.ReadExactlyAsync(frame);
                var job = Encoding.ASCII.GetString(frame, 0, 22);
                if (!job.StartsWith("clean-", StringComparison.Ordinal) || frame[^1] != '\n' ||
                    !job.Skip(6).All(char.IsAsciiLetterOrDigit) || !requests.TryWrite(job))
                    break;
            }
        }
        catch (IOException) { }
        finally
        {
            parent.Cancel();
            requests.TryComplete();
        }
    }
}

internal sealed class CleanSetupException(string message, Exception inner) : Exception(message, inner);
