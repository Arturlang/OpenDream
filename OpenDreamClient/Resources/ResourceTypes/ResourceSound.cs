using System.IO;
using JetBrains.Annotations;
using OpenDreamShared.Network.Messages;
using Robust.Client.Audio;

namespace OpenDreamClient.Resources.ResourceTypes;

[UsedImplicitly]
public sealed class ResourceSound(int id, byte[] data) : DreamResource(id, data) {
    private AudioStream? _stream;

    /// <summary>The sample rate in the file's header, or 0 when it cannot be read</summary>
    public int SampleRate { get; } = OpenDreamClient.Audio.SoundSettings.ReadSampleRate(data);

    private List<Action<AudioStream?>>? _streamWaiters;

    /// <summary>
    /// The stream for a play. An ogg file not decoded yet is decoded on a worker thread and the callback comes in a
    /// later frame: its first play stopped the frame for 3-45 ms (a /tg/ explosion, a door) before.
    /// </summary>
    public void LoadStreamAsync(MsgSound.FormatType format, IAudioManager audioManager, Action<AudioStream?> loaded) {
        if (_stream != null || format != MsgSound.FormatType.Ogg || !AsyncDecode) {
            loaded(GetStream(format, audioManager));
            return;
        }

        if (_streamWaiters != null) {
            _streamWaiters.Add(loaded);
            return;
        }

        _streamWaiters = new List<Action<AudioStream?>> { loaded };
        audioManager.LoadAudioOggVorbisAsync(Data, null, stream => {
            _stream ??= stream;
            var waiters = _streamWaiters;
            _streamWaiters = null;
            foreach (var waiter in waiters)
                waiter(_stream);
        });
    }

    /// <summary>Test probe "sounddecode off": the decode on the main thread at the play, as before</summary>
    public static bool AsyncDecode = true;

    public AudioStream? GetStream(MsgSound.FormatType format, IAudioManager audioManager) {
        if (_stream == null) {
            switch (format) {
                case MsgSound.FormatType.Ogg:
                    _stream = audioManager.LoadAudioOggVorbis(new MemoryStream(Data));
                    break;
                case MsgSound.FormatType.Wav:
                    _stream = audioManager.LoadAudioWav(new MemoryStream(Data));
                    break;
                default:
                    Logger.GetSawmill("opendream.audio").Fatal("Only *.ogg and *.wav audio files are supported.");
                    break;
            }
        }

        return _stream;
    }
}
