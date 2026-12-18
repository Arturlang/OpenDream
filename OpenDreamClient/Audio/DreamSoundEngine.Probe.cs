using OpenDreamShared.Network.Messages;
using Robust.Client.Audio;
using Robust.Shared.Audio.Components;

namespace OpenDreamClient.Audio;

/// <summary>
/// A log of what the server told the client to play and what was given to OpenAL, for the test probe ("sounds").
/// </summary>
public sealed partial class DreamSoundEngine {
    private sealed class LogEntry {
        public double Ms;
        public string Kind = "play";
        public SoundData Data;
        public int ChannelUsed;
        public string Mode = "";
        public bool Replaced;
        public (EntityUid Entity, AudioComponent Component)? Source;
        public AudioSourceState? AtStart;
        public AudioSourceState? Last;
        // When the engine first started the source (it waits for its next audio update), -1 before
        public double StartMs = -1;
        // Probe frames at the message and at the start: a count that other work on the machine does not change
        public long Frame, StartFrame = -1;
    }

    private long _probeFrames;

    /// <summary>Probe only, each frame update: note when each logged source starts</summary>
    public void ProbeFrame() {
        _probeFrames++;
        for (var i = _log.Count - 1; i >= 0; i--) {
            var entry = _log[i];
            if (entry.StartMs >= 0 || entry.Source is not { } source)
                continue;
            if (_logClock.Elapsed.TotalMilliseconds - entry.Ms > 10000)
                break;
            if (!_entityManager.Deleted(source.Entity) && source.Component.Started) {
                entry.StartMs = _logClock.Elapsed.TotalMilliseconds;
                entry.StartFrame = _probeFrames;
            }
        }
    }

    private const int LogLimit = 4096; // Case netstorm counts hundreds of sounds a second
    private readonly List<LogEntry> _log = new();
    private readonly System.Diagnostics.Stopwatch _logClock = System.Diagnostics.Stopwatch.StartNew();

    private LogEntry AddLog(string kind, SoundData data) {
        var entry = new LogEntry { Ms = _logClock.Elapsed.TotalMilliseconds, Kind = kind, Data = data, Frame = _probeFrames };
        _log.Add(entry);
        if (_log.Count > LogLimit)
            _log.RemoveAt(0);
        return entry;
    }

    private AudioSourceState? ReadState((EntityUid Entity, AudioComponent Component)? source) {
        if (source == null || _audioSystem == null || _entityManager.Deleted(source.Value.Entity))
            return null;

        return _audioSystem.GetSourceState(source.Value.Component);
    }

    /// <summary>The log and the listener, as probe JSON; clear empties the log after</summary>
    public Dictionary<string, object?> DescribeLog(bool clear) {
        if (_audioSystem == null)
            _entitySystemManager.Resolve(ref _audioSystem);

        var listener = _audioSystem.GetListenerState();
        var sounds = new List<object?>();
        foreach (var entry in _log) {
            var now = ReadState(entry.Source);
            if (now != null)
                entry.Last = now;

            var d = entry.Data;
            var row = new Dictionary<string, object?> {
                ["ms"] = (float)entry.Ms, ["kind"] = entry.Kind, ["file"] = d.File, ["channel"] = (int)d.Channel,
                ["channel_used"] = entry.ChannelUsed, ["volume"] = (int)d.Volume, ["frequency"] = d.Frequency,
                ["x"] = d.OffsetPosition.X, ["y"] = d.OffsetPosition.Y, ["z"] = d.OffsetPosition.Z,
                ["falloff"] = d.Falloff, ["environment"] = d.Environment,
                ["environment_list"] = FloatList(d.EnvironmentList), ["echo"] = FloatList(d.Echo),
                ["status"] = (int)d.Status, ["wait"] = d.Wait, ["repeat"] = (int)d.Repeat, ["offset"] = d.Offset,
                ["atom"] = d.Atom.IsValid(), ["mode"] = entry.Mode, ["replaced"] = entry.Replaced,
                ["alive"] = now != null, ["start_ms"] = entry.StartMs >= 0 ? (float)entry.StartMs : null,
                ["frame"] = entry.Frame, ["start_frame"] = entry.StartFrame >= 0 ? entry.StartFrame : null,
                ["al_start"] = Describe(entry.AtStart, listener), ["al"] = Describe(entry.Last, listener),
                // Seconds into the sound now (OpenAL's offset): a long sound must go on at the speed of time
                ["position"] = now != null ? entry.Source!.Value.Component.PlaybackPosition : null
            };
            sounds.Add(row);
        }

        if (clear)
            _log.Clear();

        return new Dictionary<string, object?> {
            ["ms"] = (float)_logClock.Elapsed.TotalMilliseconds,
            ["live_sources"] = LiveSources(),
            ["virtual_sounds"] = _virtual.Count,
            ["listener"] = new Dictionary<string, object?> {
                ["x"] = listener.Position.X, ["y"] = listener.Position.Y, ["z"] = listener.Position.Z,
                ["hrtf"] = listener.Hrtf, ["distance_model"] = listener.DistanceModel,
                ["doppler"] = listener.DopplerFactor, ["efx"] = listener.Efx,
                ["environment"] = _environmentName,
                // Test clients (ODH_BACKGROUND=1) must have 0 here: they make no sound
                ["master_volume"] = IoCManager.Resolve<Robust.Shared.Configuration.IConfigurationManager>()
                    .GetCVar(Robust.Shared.CVars.AudioMasterVolume)
            },
            ["sounds"] = sounds
        };
    }

    private static List<object?>? FloatList(float[]? values) {
        if (values == null)
            return null;

        var list = new List<object?>(values.Length);
        foreach (var v in values)
            list.Add(v);
        return list;
    }

    /// <summary>
    /// A source's OpenAL values and what they give: the position from the listener on its axes (x right, y up,
    /// z back), the distance gain of the inverse clamped model, and the pan (x / distance)
    /// </summary>
    private static Dictionary<string, object?>? Describe(AudioSourceState? state, AudioListenerState listener) {
        if (state is not { } s)
            return null;

        var rel = s.Relative ? s.Position : s.Position - listener.Position;
        var distance = rel.Length();
        var clamped = Math.Clamp(distance, s.ReferenceDistance, Math.Max(s.ReferenceDistance, s.MaxDistance));
        var distanceGain = s.ReferenceDistance / (s.ReferenceDistance + s.RolloffFactor * (clamped - s.ReferenceDistance));
        return new Dictionary<string, object?> {
            ["relative"] = s.Relative, ["rx"] = rel.X, ["ry"] = rel.Y, ["rz"] = rel.Z, ["distance"] = distance,
            ["gain"] = s.Gain, ["pitch"] = s.Pitch, ["ref"] = s.ReferenceDistance, ["rolloff"] = s.RolloffFactor,
            ["max"] = s.MaxDistance, ["looping"] = s.Looping, ["playing"] = s.Playing, ["occlusion"] = s.Occlusion,
            ["aux"] = s.AuxiliarySlot, ["send_gain"] = s.SendGain, ["send_gain_hf"] = s.SendGainHF,
            ["distance_gain"] = distanceGain, ["pan"] = distance > 0 ? rel.X / distance : 0f,
            ["channels"] = s.Channels, ["spatialize"] = s.Spatialize
        };
    }
}
