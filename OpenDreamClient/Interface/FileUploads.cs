using System.IO;
using System.Threading.Tasks;
using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Network.Messages;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;
using Robust.Shared.Network;

namespace OpenDreamClient.Interface;

/// <summary>
/// Lets the player pick a file for input() as file and for verb arguments. The server gets the name and size first
/// and then requests the data.
/// </summary>
internal sealed partial class FileUploads {
    private static readonly string[] IconExtensions = { "dmi", "png", "gif", "jpg", "jpeg", "bmp" };
    private static readonly string[] SoundExtensions = { "ogg", "wav", "mid", "midi", "mod", "xm", "it", "s3m" };

    [Dependency] private IFileDialogManager _dialogs = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IClientNetManager _netManager = default!;

    private readonly DreamInterfaceManager _interfaceManager;
    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.uploads");
    private readonly Dictionary<int, byte[]> _offered = new();
    private int _nextId = 1;
    private int _server;
    private Task _lastDialog = Task.CompletedTask;

    /// <summary>For testing. Replaces the file dialog.</summary>
    public static Func<FileDialogFilters?, (Stream? File, string? Name)>? TestDialog;

    /// <summary>For testing. Skips the client's size check.</summary>
    public static bool TestNoLimit;

    public FileUploads(DreamInterfaceManager interfaceManager) {
        IoCManager.InjectDependencies(this);
        _interfaceManager = interfaceManager;
        _netManager.RegisterNetMessage<MsgUploadAnswer>(RxUploadAnswer);
        _netManager.RegisterNetMessage<MsgUploadPart>();
    }

    public static bool TakesFile(DreamValueType types) =>
        (types & (DreamValueType.File | DreamValueType.Sound | DreamValueType.Icon)) != 0;

    /// <summary>Drops the offered files after a disconnect</summary>
    public void Reset() {
        _server++;
        _offered.Clear();
    }

    /// <summary>Opens the file dialog. Gives a <see cref="ClientFile"/>, or null if no file was picked.</summary>
    public async void Pick(DreamValueType types, Action<DreamValueType, object?>? onPicked) {
        var server = _server;
        var last = _lastDialog;
        var closed = new TaskCompletionSource();
        _lastDialog = closed.Task;
        await last;

        ClientFile? file = null;
        try {
            if (server == _server)
                file = await PickFile(types, server);
        } catch (ArgumentException) {
            // Thrown by the stock engine when a Linux player cancels
        } catch (Exception e) {
            _sawmill.Error($"Failed to read the picked file: {e}");
            if (server == _server)
                ShowError("Couldn't read that file.");
        }

        closed.SetResult();
        if (server != _server)
            return;

        if (file != null)
            onPicked?.Invoke(DreamValueType.File, file.Value);
        else
            onPicked?.Invoke(DreamValueType.Null, null);
    }

    private async Task<ClientFile?> PickFile(DreamValueType types, int server) {
        var filters = Filters(types);
        Stream? stream;
        string? name;
        if (TestDialog != null)
            (stream, name) = TestDialog(filters);
        else
            (stream, name) = await _dialogs.GetFileAndName(filters, FileAccess.Read, FileShare.ReadWrite);

        if (stream == null)
            return null;

        await using (stream) {
            if (server != _server)
                return null;

            if (stream.Length > _cfg.GetCVar(OpenDreamCVars.UploadMaxMb) * 1024L * 1024L && !TestNoLimit) {
                ShowTooLarge();
                return null;
            }

            var data = new byte[stream.Length];
            await stream.ReadExactlyAsync(data);
            if (server != _server)
                return null;

            var file = new ClientFile(_nextId++, name ?? string.Empty, data.Length);
            _offered.Add(file.Id, data);
            return file;
        }
    }

    private static FileDialogFilters? Filters(DreamValueType types) {
        if ((types & DreamValueType.File) != 0)
            return null;

        var extensions = new List<string>();
        if ((types & DreamValueType.Icon) != 0)
            extensions.AddRange(IconExtensions);
        if ((types & DreamValueType.Sound) != 0)
            extensions.AddRange(SoundExtensions);
        return new FileDialogFilters(new FileDialogFilters.Group(extensions));
    }

    private void RxUploadAnswer(MsgUploadAnswer message) {
        if (!_offered.Remove(message.FileId, out var data))
            return;

        if (message.Answer == UploadAnswer.TooLarge)
            ShowTooLarge();
        if (message.Answer != UploadAnswer.Send)
            return;

        for (var offset = 0; offset < data.Length; offset += MsgUploadPart.PartSize) {
            var length = Math.Min(MsgUploadPart.PartSize, data.Length - offset);
            _netManager.ClientSendMessage(new MsgUploadPart {
                FileId = message.FileId,
                Data = data.AsSpan(offset, length).ToArray()
            });
        }
    }

    private void ShowTooLarge() {
        ShowError($"That file is too large. The limit is {_cfg.GetCVar(OpenDreamCVars.UploadMaxMb)} MB.");
    }

    private void ShowError(string message) {
        _interfaceManager.OpenAlert("Upload", message, "Ok", null, null, null);
    }
}
