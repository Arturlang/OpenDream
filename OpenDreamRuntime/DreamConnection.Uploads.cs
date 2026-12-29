using System.IO;
using System.Threading.Tasks;
using OpenDreamRuntime.Resources;
using OpenDreamShared;
using OpenDreamShared.Dream;
using OpenDreamShared.Network.Messages;

namespace OpenDreamRuntime;

public sealed partial class DreamConnection {
    private const DreamValueType FileTypes = DreamValueType.File | DreamValueType.Sound | DreamValueType.Icon;

    private sealed class Upload(ClientFile file) {
        public readonly ClientFile File = file;
        public readonly MemoryStream Data = new();
        public readonly TaskCompletionSource<byte[]?> Done = new();
    }

    // Only one upload runs at a time
    private Upload? _upload;
    private Task _lastUpload = Task.CompletedTask;

    /// <summary>Open input() prompts that accept a file, and their types</summary>
    private readonly Dictionary<int, DreamValueType> _filePrompts = new();

    public static bool TakesFile(DreamValueType types) => (types & FileTypes) != 0;

    /// <summary>
    /// Requests a file the player picked. Null if it's too large, AllowUpload() refuses it or the player leaves.
    /// </summary>
    /// <param name="types">The types that the prompt or verb argument accepts</param>
    public async Task<DreamResource?> ReceiveFile(ClientFile file, DreamValueType types) {
        var last = _lastUpload;
        var turn = new TaskCompletionSource();
        _lastUpload = turn.Task;
        await last;

        try {
            var name = UploadedFile.CleanName(file.Name ?? string.Empty);
            var limit = _config.GetCVar(OpenDreamCVars.UploadMaxMb) * 1024L * 1024L;
            if (file.Size < 0 || file.Size > limit) {
                Send(new MsgUploadAnswer { FileId = file.Id, Answer = UploadAnswer.TooLarge });
                return null;
            }

            if (Client == null || !await AllowUpload(name, file.Size) || Session == null) {
                Send(new MsgUploadAnswer { FileId = file.Id, Answer = UploadAnswer.Refused });
                return null;
            }

            var upload = new Upload(file);
            if (file.Size == 0)
                upload.Done.SetResult([]);
            else
                _upload = upload;

            Send(new MsgUploadAnswer { FileId = file.Id, Answer = UploadAnswer.Send });
            if (await upload.Done.Task is not { } data)
                return null;

            var read = await Task.Run(() => UploadedFile.Read(data, types));
            return _resourceManager.AddUpload(read, name);
        } catch (Exception e) {
            _sawmill.Error($"Upload from {Key} failed: {e}");
            return null;
        } finally {
            turn.SetResult();
        }
    }

    private Task<bool> AllowUpload(string name, int size) {
        var allowed = new TaskCompletionSource<bool>();
        var client = Client!;

        DreamThread.Run("AllowUpload", async state => {
            var result = false;
            try {
                using var value = await state.Call(client.GetProc("AllowUpload"), client, Mob, new DreamValue(name), new DreamValue(size));
                result = value.IsTruthy();
            } finally {
                allowed.TrySetResult(result);
            }

            return DreamValue.Null;
        }).Dispose();
        return allowed.Task;
    }

    public void HandleMsgUploadPart(MsgUploadPart message) {
        if (_upload is not { } upload || upload.File.Id != message.FileId)
            return;

        if (message.Data.Length == 0 || upload.Data.Length + message.Data.Length > upload.File.Size) {
            _sawmill.Warning($"{message.MsgChannel}: Bad upload of file {message.FileId}");
            EndUpload(null);
            return;
        }

        upload.Data.Write(message.Data);
        if (upload.Data.Length == upload.File.Size)
            EndUpload(upload.Data.ToArray());
    }

    private void EndUpload(byte[]? data) {
        var upload = _upload;
        _upload = null;
        upload?.Done.SetResult(data);
    }

    private async void FinishFilePrompt(Action<DreamValue> promptEvent, ClientFile file, DreamValueType types) {
        var resource = await ReceiveFile(file, types);
        promptEvent.Invoke(resource != null ? new DreamValue(resource) : DreamValue.Null);
    }
}
