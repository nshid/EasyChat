using System.IO;
using System.Media;
using System.Reflection;

namespace EasyChat.Services;

/// <summary>
/// Plays embedded WAV notification sounds safely with mute control.
/// </summary>
public sealed class SoundNotificationService : IDisposable
{
    private readonly MemoryStream? _soundStream;
    private readonly SoundPlayer? _player;
    private readonly object _sync = new();
    private bool _disposed;

    public bool IsMuted { get; set; }

    public SoundNotificationService()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = assembly
                .GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("button-46.wav", StringComparison.OrdinalIgnoreCase));

            if (resourceName is not null)
            {
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream is not null)
                {
                    _soundStream = new MemoryStream();
                    stream.CopyTo(_soundStream);
                    _soundStream.Position = 0;
                    _player = new SoundPlayer(_soundStream);
                    _player.Load();
                }
            }
        }
        catch
        {
            // Gracefully disable audio if unavailable on host system.
        }
    }

    public void PlayNotification()
    {
        if (IsMuted || _disposed)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || _player is null || _soundStream is null)
            {
                return;
            }

            try
            {
                _soundStream.Position = 0;
                _player.Play();
            }
            catch
            {
                // Ignore playback errors (e.g., no audio device).
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _player?.Dispose();
            _soundStream?.Dispose();
        }
    }
}
