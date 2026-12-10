namespace OpenDreamShared.Network.Messages;

/// <summary>
/// The ordered channel of the interface messages (output, browse, winset, prompts, sounds, stat panels). They keep
/// their order among themselves, but not with the entity events on channel 0: new appearances, flicks and
/// animations no longer wait behind chat or a tgui payload (TG-49: 300 KB of output held a new look for seconds on
/// a 150 ms link, while the state that used it was there).
/// </summary>
public static class UiChannel {
    public const int Channel = 1;
}
