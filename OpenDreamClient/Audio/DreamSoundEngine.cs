using OpenDreamClient.Resources;
using OpenDreamClient.Resources.ResourceTypes;
using OpenDreamShared.Network.Messages;
using Robust.Client.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Effects;
using Robust.Shared.Map;
using Robust.Shared.Network;

namespace OpenDreamClient.Audio;

public sealed partial class DreamSoundEngine : IDreamSoundEngine {
    private const int SoundChannelLimit = 1024;

    [Dependency] private IDreamResourceManager _resourceManager = default!;
    [Dependency] private ILogManager _logManager = default!;
    [Dependency] private INetManager _netManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IAudioManager _audioManager = default!;
    [Dependency] private Robust.Shared.Timing.IGameTiming _timing = default!;
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _cfg = default!;
    private AudioSystem? _audioSystem;

    // The one environment reverb (BYOND has one for all 3D sounds): its slot, its effect, and what it is now
    private EntityUid? _environmentAux, _environmentEffect;
    private string _environmentName = "off";

    /// <summary>Beyond this distance (tiles) a 3D sound gets no quieter; BYOND has no cut-off either</summary>
    private const float SoundMaxDistance = 1000f;

    private ISawmill _sawmill = default!;

    // Channels 1 to 1024, then as many for sounds on channel 0 (auto)
    private readonly DreamSoundChannel?[] _channels = new DreamSoundChannel[SoundChannelLimit * 2];

    public void Initialize() {
        _sawmill = _logManager.GetSawmill("opendream.audio");

        _netManager.RegisterNetMessage<MsgSound>(RxSound);
        _netManager.RegisterNetMessage<MsgSoundQuery>(RxSoundQuery);
        _netManager.RegisterNetMessage<MsgSoundQueryResponse>();

        _netManager.Disconnect += DisconnectedFromServer;
        _cfg.OnValueChanged(OpenDreamShared.OpenDreamCVars.AudioSerial, on => AudioSystem.SerialUpdate = on, true);
    }

    public void PlaySound(SoundData soundData, MsgSound.FormatType format, ResourceSound sound) {
        if (_audioSystem == null)
            _entitySystemManager.Resolve(ref _audioSystem);

        var channel = (int)soundData.Channel;

        if (channel == 0) {
            // First free auto channel. BYOND: auto channels never conflict with numbered ones.
            for (int i = SoundChannelLimit; i < _channels.Length; i++) {
                //if it's null, deleted, or queued for deletion, it's free
                if (_channels[i] == null || _entityManager.Deleted(_channels[i]!.Source.Entity) || _entityManager.IsQueuedForDeletion(_channels[i]!.Source.Entity) ) {
                    channel = i + 1;
                    break;
                }
            }

            if (channel == 0) {
                _sawmill.Error("Failed to find a free audio channel to play a sound on");
                return;
            }
        }

        var logEntry = AddLog("play", soundData);
        logEntry.ChannelUsed = channel;
        logEntry.Replaced = ChannelPlaying(channel);
        StopChannel(channel);

        var dipAt = Robust.Shared.Timing.LoopStats.DipOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var stream = sound.GetStream(format, _audioManager);
        if (dipAt != 0)
            Robust.Shared.Timing.LoopStats.DipAddTicks("sound_stream_us", System.Diagnostics.Stopwatch.GetTimestamp() - dipAt);
        if (stream == null) {
            _sawmill.Error($"Failed to load audio ${sound}");
            return;
        }

        // OpenAL has a fixed number of sources (OpenAL Soft: 256). In an explosion storm every sound past that
        // failed and logged an error with a stack trace: the client drew 5 frames a second (MISC-29). As FMOD
        // (BYOND) gives its voices to the sounds heard, a sound not heard waits with no source (TG-24).
        var length = (float)stream.Length.TotalSeconds;
        if (!MakeRoomForSound(SoundSettings.Audibility(soundData))) {
            logEntry.Mode = channel <= SoundChannelLimit ? "virtual" : "no_voice";
            if (channel <= SoundChannelLimit)
                MakeVirtual(channel, soundData, format, sound, length, soundData.Offset);
            return;
        }

        AudioParams audioParams = AudioParams.Default
            .WithVolume(Robust.Shared.Audio.Systems.SharedAudioSystem.GainToVolume(SoundSettings.Gain(soundData.Volume, soundData.Echo)))
            .WithPlayOffset(soundData.Offset)
            .WithLoop(soundData.Repeat != 0)
            .WithPitchScale(SoundSettings.PitchScale(soundData.Frequency, sound.SampleRate))
            .WithReferenceDistance(SoundSettings.FullVolumeDistance(soundData.Falloff))
            .WithRolloffFactor(1f)
            .WithMaxDistance(SoundMaxDistance);

        // x/y/z are tiles from the listener, or from the atom when the sound has one (BYOND)
        var offset = SoundSettings.MapOffset(soundData.OffsetPosition);
        (EntityUid Entity, AudioComponent Component)? source;
        if (soundData.Atom != NetEntity.Invalid && _entityManager.TryGetEntity(soundData.Atom, out var atomEntity)) {
            if (offset != Vector2.Zero) {
                var coordinates = new EntityCoordinates(atomEntity.Value, offset);
                source = _audioSystem.PlayStatic(stream, coordinates, null, audioParams);
                logEntry.Mode = "atom_offset";
            } else {
                source = _audioSystem.PlayEntity(stream, atomEntity.Value, null, audioParams);
                logEntry.Mode = "atom";
            }

            if (source != null) {
                _audioSystem.SetSpatialize(source.Value.Component, true);
                // BYOND has no occlusion: no ray to the listener each audio update (OD's mask hits nothing anyway)
                source.Value.Component.Flags |= AudioFlags.NoOcclusion;
            }
        } else if (soundData.OffsetPosition != default) {
            // A 3D sound without an atom: x/y/z from the listener, on the listener's axes. TGMC plays nearly all
            // sounds this way. Not placed on the map: the engine's listener is 5 units under the map.
            source = _audioSystem.PlayGlobal(stream, null, audioParams);
            if (source != null) {
                var component = source.Value.Component;
                _audioSystem.SetPosition3D(component, SoundSettings.ListenerOffset(soundData.OffsetPosition), true);
                // A stereo file too is one point that falls off with distance (FMOD's 3D spread 0)
                _audioSystem.SetSpatialize(component, true);
                _audioSystem.SetDistances(component, SoundSettings.FullVolumeDistance(soundData.Falloff), SoundMaxDistance);
            }

            logEntry.Mode = "listener_relative";
        } else {
            source = _audioSystem.PlayGlobal(stream, null, audioParams);
            logEntry.Mode = "global";
        }

        if (source == null) {
            _sawmill.Error($"Failed to play audio ${sound}");
            return;
        }

        var is3D = SoundSettings.Is3D(soundData.OffsetPosition, soundData.Atom != NetEntity.Invalid,
            soundData.Environment, soundData.EnvironmentList != null);
        var newChannel = new DreamSoundChannel(_audioSystem, source.Value, soundData) {
            Is3D = is3D,
            RoomSend = SoundSettings.RoomSend(soundData.Echo),
            Relative3D = logEntry.Mode == "listener_relative",
            SampleRate = sound.SampleRate,
            Resource = sound,
            Format = format,
            Length = length
        };

        // SOUND_MUTE: plays with no sound, so a SOUND_UPDATE can unmute it. SOUND_PAUSED: waits for an update.
        if ((soundData.Status & SoundData.StatusMute) != 0)
            _audioSystem.SetVolume(source.Value.Entity, float.NegativeInfinity, source.Value.Component);
        if ((soundData.Status & SoundData.StatusPaused) != 0)
            _audioSystem.SetState(source.Value.Entity, AudioState.Paused, component: source.Value.Component);

        _channels[channel - 1] = newChannel;
        if (channel > SoundChannelLimit) {
            if (_autoStarted.Count >= SoundChannelLimit)
                _autoStarted.Dequeue(); // Long ended, in all likelihood
            _autoStarted.Enqueue((channel, source.Value.Entity));
        }

        SetEnvironment(soundData);
        SetReverbSend(newChannel);
        logEntry.Source = source;
        logEntry.AtStart = ReadState(source);
    }

    /// <summary>
    /// BYOND: sound.environment sets the reverb of all 3D sounds until another is set. -1 is no change, below -1
    /// is off, 0 to 25 a preset, a list custom settings. Off at first.
    /// </summary>
    private void SetEnvironment(SoundData soundData) {
        ReverbProperties properties;
        if (soundData.EnvironmentList != null) {
            properties = SoundSettings.CustomEnvironment(soundData.EnvironmentList);
            _environmentName = "custom";
        } else if (soundData.Environment >= 0 && soundData.Environment < SoundSettings.EnvironmentPresets.Length) {
            properties = SoundSettings.EnvironmentPresets[soundData.Environment];
            _environmentName = $"preset {soundData.Environment}";
        } else if (soundData.Environment < -1) {
            if (_environmentName == "off")
                return;

            _environmentName = "off";
            UpdateReverbSends();
            return;
        } else {
            return;
        }

        if (_environmentAux == null || _entityManager.Deleted(_environmentAux.Value) ||
            _environmentEffect == null || _entityManager.Deleted(_environmentEffect.Value)) {
            var aux = _audioSystem!.CreateAuxiliary();
            var effect = _audioSystem.CreateEffect();
            _environmentAux = aux.Entity;
            _environmentEffect = effect.Entity;
            _audioSystem.SetEffectPreset(effect.Entity, effect.Component, properties);
            _audioSystem.SetEffect(aux.Entity, aux.Component, effect.Entity);
        } else if (_entityManager.TryGetComponent<AudioEffectComponent>(_environmentEffect.Value, out var effectComp)) {
            _audioSystem!.SetEffectPreset(_environmentEffect.Value, effectComp, properties);
        }

        UpdateReverbSends();
    }

    /// <summary>The playing 3D sounds take the environment of now</summary>
    private void UpdateReverbSends() {
        foreach (var ch in _channels) {
            if (ch != null && !_entityManager.Deleted(ch.Source.Entity))
                SetReverbSend(ch);
        }
    }

    /// <summary>A 3D sound goes to the environment reverb at its echo Room level; other sounds stay dry</summary>
    private void SetReverbSend(DreamSoundChannel ch) {
        var on = ch.Is3D && _environmentName != "off" && _environmentAux != null;
        _audioSystem!.SetAuxiliarySend(ch.Source.Entity, ch.Source.Component, on ? _environmentAux : null,
            on ? ch.RoomSend.Gain : 0f, ch.RoomSend.GainHF);
    }

    /// <summary>From this many sources, each new sound stops the oldest auto channel sound</summary>
    private const int SoftLiveSounds = 160;

    /// <summary>Sources at most, below OpenAL Soft's 256 (the engine's own sounds use some): no new sound past it</summary>
    private const int MaxLiveSounds = 224;

    // Auto channels in the order their sounds started, with the source each had
    private readonly Queue<(int Channel, EntityUid Source)> _autoStarted = new();
    private int _droppedSounds;
    private uint _stopsFrame;
    private int _stopsNow, _stopsBefore;

    /// <summary>
    /// False if the new sound gets no source. From <see cref="SoftLiveSounds"/> on, a sound not heard (muted, volume 0)
    /// gets none, and a heard one takes the source of the quietest sound quieter than it (that one waits with no
    /// source), else of the oldest auto channel sound. /tg/ keeps hundreds of sounds that are not heard: sound tokens
    /// out of range (SOUND_MUTE), and in space every sound at volume 0. They took all sources and each new sound was
    /// dropped (TG-24: 8500 in a Bubberstation session).
    /// </summary>
    private bool MakeRoomForSound(float audibility) {
        // A stopped sound keeps its OpenAL source until its entity is deleted and the engine frees the source, a
        // frame or two later: count the stops of this frame and the one before too
        UpdateStopFrame();
        var live = _stopsNow + _stopsBefore + LiveSources();

        if (live >= SoftLiveSounds) {
            if (audibility <= 0f)
                return false;

            if (!GiveUpQuietest(audibility)) {
                while (_autoStarted.TryDequeue(out var oldest)) {
                    var ch = _channels[oldest.Channel - 1];
                    if (ch == null || ch.Source.Entity != oldest.Source || _entityManager.Deleted(ch.Source.Entity))
                        continue; // Ended or replaced already

                    StopChannel(oldest.Channel); // Its source is free a frame or two later
                    break;
                }
            }
        }

        if (live < MaxLiveSounds)
            return true;

        if (_droppedSounds++ % 100 == 0)
            _sawmill.Warning($"{live} sound sources in use: a new sound gets none ({_droppedSounds} so far)");
        return false;
    }

    private int LiveSources() {
        var live = 0;
        foreach (var ch in _channels) {
            if (ch != null && !_entityManager.Deleted(ch.Source.Entity))
                live++;
        }

        return live;
    }

    /// <summary>The quietest sound quieter than <paramref name="audibility"/> gives up its source; false if none</summary>
    private bool GiveUpQuietest(float audibility) {
        var quietest = -1;
        var least = audibility;
        for (var i = 0; i < _channels.Length; i++) {
            var ch = _channels[i];
            if (ch == null || _entityManager.Deleted(ch.Source.Entity))
                continue;

            var a = SoundSettings.Audibility(ch.Data);
            if (a >= least)
                continue;

            quietest = i;
            least = a;
            if (a <= 0f)
                break;
        }

        if (quietest < 0)
            return false;

        var channel = quietest + 1;
        var old = _channels[quietest]!;
        var position = old.Source.Component.PlaybackPosition;
        StopChannel(channel); // Its source is free a frame or two later
        if (channel <= SoundChannelLimit && old.Resource != null)
            MakeVirtual(channel, old.Data, old.Format, old.Resource, old.Length, position);
        return true;
    }

    /// <summary>
    /// A sound with no source (FMOD: a virtual voice). It keeps its place in time; a SOUND_UPDATE that makes it heard
    /// starts it again there.
    /// </summary>
    private sealed class VirtualSound {
        public SoundData Data;
        public MsgSound.FormatType Format;
        public ResourceSound Sound = default!;
        public TimeSpan Start;
        public float Length;
    }

    // Numbered channels only: an auto channel sound gets no update of its own
    private readonly Dictionary<int, VirtualSound> _virtual = new();

    private void MakeVirtual(int channel, SoundData data, MsgSound.FormatType format, ResourceSound sound, float length, float offset) {
        _virtual[channel] = new VirtualSound {
            Data = data, Format = format, Sound = sound, Length = length,
            Start = _timing.RealTime - TimeSpan.FromSeconds(Math.Max(0f, offset))
        };
    }

    /// <summary>A sound with no source is heard again: it starts where it would be now; a play-once sound that ended in the meantime is gone</summary>
    private void Revive(int channel, VirtualSound v) {
        _virtual.Remove(channel);
        var elapsed = (float)(_timing.RealTime - v.Start).TotalSeconds;
        if (v.Data.Repeat == 0 && elapsed >= v.Length)
            return;

        var data = v.Data;
        data.Offset = data.Repeat != 0 && v.Length > 0 ? elapsed % v.Length : elapsed;
        data.Status = (byte)(data.Status & ~SoundData.StatusUpdate);
        PlaySound(data, v.Format, v.Sound);
    }

    /// <summary>A SOUND_UPDATE for a sound with no source</summary>
    private void UpdateVirtual(int channel, VirtualSound v, SoundData update) {
        v.Data = SoundSettings.MergeUpdate(v.Data, update);
        if (SoundSettings.Audibility(v.Data) > 0f)
            Revive(channel, v);
    }

    private void UpdateStopFrame() {
        var frame = _timing.CurFrame;
        if (frame == _stopsFrame)
            return;

        _stopsBefore = frame == _stopsFrame + 1 ? _stopsNow : 0;
        _stopsNow = 0;
        _stopsFrame = frame;
    }

    /// <summary>A source on the channel is still playing</summary>
    private bool ChannelPlaying(int channel) {
        var ch = _channels[channel - 1];
        return ch != null && !_entityManager.Deleted(ch.Source.Entity) && ReadState(ch.Source) is { Playing: true };
    }

    public void PlaySound(SoundData soundData, MsgSound.FormatType format, string resourcePath) {
        _resourceManager.LookupResourceAsync(resourcePath,
            resourceId => _resourceManager.LoadResourceAsync<ResourceSound>(
                resourceId,
                sound => PlaySound(soundData, format, sound)),
            () => _sawmill.Error($"Failed to find audio resource \"{resourcePath}\""));
    }

    public void StopChannel(int channel) {
        _virtual.Remove(channel);
        ref DreamSoundChannel? ch = ref _channels[channel - 1];

        if (ch != null && !_entityManager.Deleted(ch.Source.Entity)) {
            UpdateStopFrame();
            _stopsNow++;
        }

        ch?.Stop();
        // This will null the corresponding index in the array.
        ch = null;
    }

    public void StopAllChannels() {
        for (int i = 0; i < _channels.Length; i++) {
            StopChannel(i + 1);
        }
    }

    /// <summary>
    /// SOUND_UPDATE: the sound on the channel takes the new settings and plays on (BYOND). Volume, mute, pause,
    /// repeat, frequency, echo and environment; x/y/z and falloff for a 3D sound placed from the listener.
    /// </summary>
    private void UpdateChannel(DreamSoundChannel ch, SoundData data) {
        var (entity, component) = ch.Source;
        var muted = (data.Status & SoundData.StatusMute) != 0;
        _audioSystem!.SetVolume(entity, Robust.Shared.Audio.Systems.SharedAudioSystem.GainToVolume(
            muted ? 0f : SoundSettings.Gain(data.Volume, data.Echo)), component);
        _audioSystem.SetPitch(component, SoundSettings.PitchScale(data.Frequency, ch.SampleRate));
        _audioSystem.SetLooping(component, data.Repeat != 0);
        if (ch.Relative3D && data.OffsetPosition != Vector3.Zero) {
            _audioSystem.SetPosition3D(component, SoundSettings.ListenerOffset(data.OffsetPosition), true);
            _audioSystem.SetDistances(component, SoundSettings.FullVolumeDistance(data.Falloff));
        }

        if ((data.Status & SoundData.StatusPaused) != 0)
            _audioSystem.SetState(entity, AudioState.Paused, component: component);
        else if (component.State == AudioState.Paused)
            _audioSystem.SetState(entity, AudioState.Playing, component: component);

        ch.RoomSend = SoundSettings.RoomSend(data.Echo);
        ch.Update(data);
        SetEnvironment(data);
        SetReverbSend(ch);
    }

    private DreamSoundChannel? LiveChannel(int channel) {
        var ch = _channels[channel - 1];
        return ch != null && !_entityManager.Deleted(ch.Source.Entity) ? ch : null;
    }

    private void RxSound(MsgSound msg) {
        var data = msg.SoundData;
        if ((data.Status & SoundData.StatusUpdate) != 0) {
            if (data.Channel == 0 && !msg.ResourceId.HasValue) {
                // No file on channel 0: the settings go to all channels
                AddLog("update_all", data);
                foreach (var each in _channels) {
                    if (each != null && !_entityManager.Deleted(each.Source.Entity))
                        UpdateChannel(each, data);
                }

                foreach (var (ch, v) in new List<KeyValuePair<int, VirtualSound>>(_virtual))
                    UpdateVirtual(ch, v, data);
                return;
            }

            if (data.Channel != 0 && LiveChannel(data.Channel) is { } live) {
                AddLog("update", data);
                UpdateChannel(live, data);
                return;
            }

            if (_virtual.TryGetValue(data.Channel, out var waiting)) {
                AddLog("update_virtual", data);
                UpdateVirtual(data.Channel, waiting, data);
                return;
            }

            if (!msg.ResourceId.HasValue) { // Nothing plays there to update
                AddLog("update_none", data);
                return;
            }
        }

        AddLog(msg.ResourceId.HasValue ? "message" : data.Channel == 0 ? "stop_all" : "stop", data);
        int channel = data.Channel;
        var numbered = channel is > 0 and <= SoundChannelLimit;
        if (msg.ResourceId.HasValue) {
            // A sound whose file is still on the way plays when it comes. A later stop or sound on its channel, a
            // stop of all channels or a disconnect makes it void: it played after them, over the newer sound
            // (MISC-29; seen with lag, the file on the way)
            var gen = numbered ? ++_channelGen[channel - 1] : 0;
            var all = _allGen;
            _resourceManager.LoadResourceAsync<ResourceSound>(msg.ResourceId.Value, sound => {
                // The same rule for a file still being decoded (ResourceSound.LoadStreamAsync)
                sound.LoadStreamAsync(msg.Format!.Value, _audioManager, _ => {
                    if (all != _allGen || numbered && gen != _channelGen[channel - 1]) {
                        AddLog("void", data);
                        return;
                    }

                    PlaySound(msg.SoundData, msg.Format!.Value, sound);
                });
            });
        } else if (channel == 0) { // No file on channel 0 stops all channels
            _allGen++;
            StopAllChannels();
        } else {
            if (numbered)
                _channelGen[channel - 1]++;
            StopChannel(channel);
        }
    }

    // Counts of the stops and sounds sent to each numbered channel, and of the stops of all: see RxSound
    private readonly int[] _channelGen = new int[SoundChannelLimit];
    private int _allGen;

    private void RxSoundQuery(MsgSoundQuery soundQuery) {
        var response = new MsgSoundQueryResponse {
            PromptId = soundQuery.PromptId,
            Sounds = GetSoundQuery()
        };
        _netManager.ClientSendMessage(response);
    }

    public List<SoundData> GetSoundQuery() {
        List<SoundData> result = new List<SoundData>();
        foreach (var channel in _channels) {
            if(channel is null) continue;
            result.Add(channel.SoundData);
        }

        // BYOND lists a sound with no voice too
        foreach (var v in _virtual.Values) {
            var data = v.Data;
            data.Offset = (float)(_timing.RealTime - v.Start).TotalSeconds;
            data.Length = v.Length;
            result.Add(data);
        }

        return result;
    }

    private void DisconnectedFromServer(object? sender, NetDisconnectedArgs e) {
        _allGen++; // A sound of the old server whose file comes later must not play
        StopAllChannels();
    }
}
