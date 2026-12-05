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
    [Dependency] private Robust.Client.Player.IPlayerManager _playerManager = default!;
    private AudioSystem? _audioSystem;

    // The one environment reverb (BYOND has one for all 3D sounds): its slot, its effect, and what it is now
    private EntityUid? _environmentAux, _environmentEffect;
    private string _environmentName = "off";

    /// <summary>Beyond this distance (tiles) a 3D sound gets no quieter; BYOND has no cut-off either</summary>
    private const float SoundMaxDistance = 1000f;

    private ISawmill _sawmill = default!;

    private readonly DreamSoundChannel?[] _channels = new DreamSoundChannel[SoundChannelLimit];

    public void Initialize() {
        _sawmill = _logManager.GetSawmill("opendream.audio");

        _netManager.RegisterNetMessage<MsgSound>(RxSound);
        _netManager.RegisterNetMessage<MsgSoundQuery>(RxSoundQuery);
        _netManager.RegisterNetMessage<MsgSoundQueryResponse>();

        _netManager.Disconnect += DisconnectedFromServer;
    }

    public void PlaySound(SoundData soundData, MsgSound.FormatType format, ResourceSound sound) {
        if (_audioSystem == null)
            _entitySystemManager.Resolve(ref _audioSystem);

        var channel = (int)soundData.Channel;

        if (channel == 0) {
            //First available channel
            for (int i = 0; i < _channels.Length; i++) {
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

        var stream = sound.GetStream(format, _audioManager);
        if (stream == null) {
            _sawmill.Error($"Failed to load audio ${sound}");
            return;
        }

        var db = 20 * MathF.Log10(soundData.Volume / 100.0f); // convert from DM volume (0-100) to OpenAL volume (db)
        AudioParams audioParams = AudioParams.Default
            .WithVolume(db)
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
        } else if (soundData.OffsetPosition != default) {
            // A 3D sound without an atom: x/y/z from the listener, on the listener's axes. TGMC plays nearly all
            // sounds this way. Not placed on the map: the engine's listener is 5 units under the map.
            source = _audioSystem.PlayGlobal(stream, null, audioParams);
            if (source != null) {
                var component = source.Value.Component;
                _audioSystem.SetPosition3D(component, SoundSettings.ListenerOffset(soundData.OffsetPosition), true);
                component.ReferenceDistance = SoundSettings.FullVolumeDistance(soundData.Falloff);
                component.MaxDistance = SoundMaxDistance;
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
            RoomSend = SoundSettings.RoomSend(soundData.Echo)
        };

        _channels[channel - 1] = newChannel;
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
        ref DreamSoundChannel? ch = ref _channels[channel - 1];

        ch?.Stop();
        // This will null the corresponding index in the array.
        ch = null;
    }

    public void StopAllChannels() {
        for (int i = 0; i < SoundChannelLimit; i++) {
            StopChannel(i + 1);
        }
    }

    private void RxSound(MsgSound msg) {
        AddLog(msg.ResourceId.HasValue ? "message" : msg.SoundData.Channel == 0 ? "stop_all" : "stop", msg.SoundData);
        if (msg.ResourceId.HasValue) {
            _resourceManager.LoadResourceAsync<ResourceSound>(msg.ResourceId.Value,
                sound => PlaySound(msg.SoundData, msg.Format!.Value, sound));
        } else if (msg.SoundData.Channel == 0) { // No file on channel 0 stops all channels
            StopAllChannels();
        } else {
            StopChannel(msg.SoundData.Channel);
        }
    }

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

        return result;
    }

    private void DisconnectedFromServer(object? sender, NetDisconnectedArgs e) {
        StopAllChannels();
    }
}
