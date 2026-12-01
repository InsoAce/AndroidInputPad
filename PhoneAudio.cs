using System.Buffers.Binary;
using System.Net.Sockets;
using NAudio.Wave;

namespace AndroidInputPad;

internal enum PhoneAudioState
{
    Off,
    Starting,
    Playing,
    Unavailable,
    OutputError
}

internal static class PhoneAudio
{
    public static async Task PlayAsync(TcpClient socket, Action<PhoneAudioState> update, CancellationToken token)
    {
        using (socket)
        {
            bool outputFailed = false;
            try
            {
                NetworkStream stream = socket.GetStream();
                var header = new byte[12];
                using (var startup = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    startup.CancelAfter(TimeSpan.FromSeconds(10));
                    await stream.ReadExactlyAsync(header.AsMemory(0, 4), startup.Token).ConfigureAwait(false);
                }
                if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0x00726177) // scrcpy "raw" codec
                {
                    update(PhoneAudioState.Unavailable);
                    return;
                }

                var format = new WaveFormat(48000, 16, 2);
                var buffer = new BufferedWaveProvider(format)
                {
                    BufferDuration = TimeSpan.FromMilliseconds(160),
                    DiscardOnBufferOverflow = true,
                    ReadFully = true
                };
                using var output = new WaveOutEvent { DeviceNumber = -1, DesiredLatency = 60, NumberOfBuffers = 3 };
                output.PlaybackStopped += (_, args) =>
                {
                    if (args.Exception is null || token.IsCancellationRequested)
                        return;
                    Volatile.Write(ref outputFailed, true);
                    update(PhoneAudioState.OutputError);
                    socket.Dispose();
                };
                try
                {
                    output.Init(buffer);
                    output.Play();
                }
                catch (Exception)
                {
                    update(PhoneAudioState.OutputError);
                    return;
                }

                var pcm = new byte[65536];
                bool first = true;
                while (!token.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
                    int length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8));
                    if (length <= 0 || length > pcm.Length || length % format.BlockAlign != 0)
                        throw new InvalidDataException("Invalid scrcpy PCM frame length.");
                    await stream.ReadExactlyAsync(pcm.AsMemory(0, length), token).ConfigureAwait(false);
                    if ((header[0] & 0x80) != 0)
                        continue;
                    buffer.AddSamples(pcm, 0, length);
                    if (first && !Volatile.Read(ref outputFailed))
                    {
                        first = false;
                        update(PhoneAudioState.Playing);
                    }
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                if (!token.IsCancellationRequested && !Volatile.Read(ref outputFailed))
                    update(PhoneAudioState.Unavailable);
            }
        }
    }
}
