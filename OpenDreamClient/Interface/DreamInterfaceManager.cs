using System.IO;
using System.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Tasks;
using OpenDreamClient.Audio;
using OpenDreamShared.Network.Messages;
using OpenDreamClient.Interface.Controls;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using OpenDreamClient.Interface.Prompts;
using OpenDreamClient.Rendering;
using OpenDreamClient.Resources;
using OpenDreamClient.Resources.ResourceTypes;
using OpenDreamShared.Dream;
using Robust.Client;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;
using Robust.Shared.Random;
using Robust.Shared.Asynchronous;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using System.Linq;
using System.Web;
using OpenDreamShared;
using Robust.Shared.Configuration;
using Robust.Client.Player;
using Robust.Shared.Graphics;
using Robust.Shared.Map;

namespace OpenDreamClient.Interface;

internal sealed partial class DreamInterfaceManager : IDreamInterfaceManager {
    private static readonly ResPath DefaultInterfaceFile = new("/OpenDream/DefaultInterface.dmf");

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IBaseClient _client = default!;
    [Dependency] private IEyeManager _eyeManager = default!;
    [Dependency] private IClientNetManager _netManager = default!;
    [Dependency] private IDreamResourceManager _dreamResource = default!;
    [Dependency] private IResourceManager _resourceManager = default!;
    [Dependency] private IFileDialogManager _fileDialogManager = default!;
    [Dependency] private ISerializationManager _serializationManager = default!;
    [Dependency] private IEntitySystemManager _entitySystemManager = default!;
    [Dependency] private IInputManager _inputManager = default!;
    [Dependency] private IUserInterfaceManager _uiManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private ITimerManager _timerManager = default!;
    [Dependency] private IUriOpener _uriOpener = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameController _gameController = default!;
    [Dependency] private ITaskManager _taskManager = default!;
    [Dependency] private IDreamSoundEngine _soundEngine = default!;
    [Dependency] private MapTextRenderer _mapTextRenderer = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    // Resolved on first use: entity systems do not exist yet when this manager is built.
    private SharedTransformSystem? _transformSystem;
    private SharedMapSystem? _mapSystem;

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.interface");

    public InterfaceDescriptor InterfaceDescriptor { get; private set; } = default!;

    public ControlWindow? DefaultWindow { get; private set; }
    public ControlOutput? DefaultOutput { get; private set; }
    public ControlInfo? DefaultInfo { get; private set; }
    public ControlMap? DefaultMap { get; private set; }

    public Dictionary<string, ControlWindow> Windows { get; } = new();
    public Dictionary<string, InterfaceMenu> Menus { get; } = new();
    public Dictionary<string, InterfaceMacroSet> MacroSets { get; } = new();
    private readonly HashSet<string> _pendingBrowseWindows = new();
    private readonly HashSet<string> _knownBrowseWindows = new();
    private readonly Dictionary<string, BrowsePopup> _browsePopups = new();

    /// <summary>Test probe: the open browse() popups by window name</summary>
    public IReadOnlyDictionary<string, BrowsePopup> TestBrowsePopups => _browsePopups;

    /// <summary>The browse() popup with this window id</summary>
    public bool TryGetBrowsePopup(string id, [NotNullWhen(true)] out BrowsePopup? popup) {
        return _browsePopups.TryGetValue(id, out popup);
    }
    private Dictionary<WindowId, ControlWindow> ClydeWindowIdToControl { get; } = new();
    public CursorHolder Cursors { get; private set; } = default!;

    public ViewRange View {
        get => _view;
        private set {
            // Cap to a view range of 45x45
            // Any larger causes crashes with RobustToolbox's GetPixel()
            if (value.Width > 45 || value.Height > 45)
                value = new(Math.Min(value.Width, 45), Math.Min(value.Height, 45));

            // The same view again (each client info message sends it) keeps the map grown for screen objects
            // outside the view. Reset, the map showed one frame of the bare view (RW-5).
            if (value.Width != _view.Width || value.Height != _view.Height || DefaultMapBounds == default)
                DefaultMapBounds = new(0, 0, value.Width, value.Height);
            _view = value;
            DefaultMap?.UpdateViewRange(_view, DefaultMapBounds);
            // A map control of the skin is made before the icon size comes: its viewport was 0x0 and it drew nothing
            foreach (var window in Windows.Values) {
                foreach (var control in window.ChildControls) {
                    if (control is ControlMap map && map != DefaultMap)
                        map.UpdateViewRange(_view);
                }
            }
        }
    }

    /// <inheritdoc/>
    public ScreenLocationBounds DefaultMapBounds { get; private set; }

    /// <inheritdoc/>
    public void UpdateDefaultMapScreenBounds(ScreenLocationBounds bounds) {
        // Same cap as the view itself, see View
        bounds = bounds with {
            Left = Math.Max(bounds.Left, bounds.Right - 45),
            Bottom = Math.Max(bounds.Bottom, bounds.Top - 45)
        };

        if (bounds == DefaultMapBounds)
            return;

        DefaultMapBounds = bounds;
        DefaultMap?.UpdateViewRange(_view, bounds);
    }

    public bool ShowPopupMenus { get; private set; } = true;
    public NetEntity Mob { get; private set; } = NetEntity.Invalid;

    /// <summary>client.color: a color matrix over the whole view, except for NO_CLIENT_COLOR</summary>
    public OpenDreamShared.Dream.ColorMatrix ClientColor { get; private set; } = OpenDreamShared.Dream.ColorMatrix.Identity;
    public int IconSize { get; private set; }
    public MapFormat MapFormat { get; private set; }

    private ViewRange _view = new(5);

    public void LoadInterfaceFromSource(string source) {
        Reset();

        DMFLexer dmfLexer = new DMFLexer(source);
        DMFParser dmfParser = new DMFParser(dmfLexer, _serializationManager);
        InterfaceDescriptor interfaceDescriptor = dmfParser.Interface();

        if (dmfParser.Errors.Count > 0) {
            foreach (string error in dmfParser.Errors) {
                _sawmill.Error(error);
            }

            // Open an error message that disconnects from the server once closed
            OpenAlert(
                "Error",
                "Encountered error(s) while parsing interface source.\nCheck the console for details.",
                "Ok", null, null,
                (_, _) => _client.DisconnectFromServer("Errors while parsing interface"));

            return;
        }

        LoadInterface(interfaceDescriptor);
    }

    private void SetupBaseDreamBinds() {
        // Set up mouse buttons not covered by Robust's default use/right-click bindings
        var commonContext = _inputManager.Contexts.GetContext("common");
        commonContext.AddFunction(OpenDreamKeyFunctions.MouseMiddle);
        commonContext.AddFunction(OpenDreamKeyFunctions.MouseButton4);
        commonContext.AddFunction(OpenDreamKeyFunctions.MouseButton5);

        _inputManager.RegisterBinding(new KeyBindingRegistration {
            Function = OpenDreamKeyFunctions.MouseMiddle,
            BaseKey = Keyboard.Key.MouseMiddle
        });
        _inputManager.RegisterBinding(new KeyBindingRegistration {
            Function = OpenDreamKeyFunctions.MouseButton4,
            BaseKey = Keyboard.Key.MouseButton4
        });
        _inputManager.RegisterBinding(new KeyBindingRegistration {
            Function = OpenDreamKeyFunctions.MouseButton5,
            BaseKey = Keyboard.Key.MouseButton5
        });
    }

    public void Initialize() {
        SetupBaseDreamBinds();

        // Off the server, the skin goes. Left in, its map drew a world that was gone: the draw threw, and after a
        // reconnect the window stayed black
        _client.RunLevelChanged += (_, args) => {
            if (args.NewLevel == ClientRunLevel.Initialize && args.OldLevel >= ClientRunLevel.Connected) {
                Reset();
                // Its fonts and icon files are the old server's too
                _mapTextRenderer.Reset();
            }
            if (args.NewLevel == ClientRunLevel.Connected) {
                RebootReconnecting = false;
                TestProbeHook.Connects++;
                // Reconnect after a lost connection goes here
                if (_netManager.ServerChannel?.RemoteEndPoint is { } endPoint)
                    _lastServer = (endPoint.Address.ToString(), (ushort)endPoint.Port);
            }
        };

        Cursors = new(_clyde);
        // The world's fps comes as the tick rate; it also caps the frames of a client whose fps is 0
        _cfg.OnValueChanged(Robust.Shared.CVars.NetTickrate, _ => ApplyFrameCap());

        _netManager.RegisterNetMessage<MsgUpdateStatPanels>(RxUpdateStatPanels);
        _netManager.RegisterNetMessage<MsgSelectStatPanel>(RxSelectStatPanel);
        _netManager.RegisterNetMessage<MsgOutput>(RxOutput);
        _netManager.RegisterNetMessage<MsgBatch>(RxBatch);
        _netManager.RegisterNetMessage<MsgAlert>(RxAlert);
        _netManager.RegisterNetMessage<MsgPrompt>(RxPrompt);
        _netManager.RegisterNetMessage<MsgPromptList>(RxPromptList);
        _netManager.RegisterNetMessage<MsgPromptResponse>();
        _netManager.RegisterNetMessage<MsgBrowse>(RxBrowse);
        _netManager.RegisterNetMessage<MsgTopic>();
        _netManager.RegisterNetMessage<MsgWinSet>(RxWinSet);
        _netManager.RegisterNetMessage<MsgWinClone>(RxWinClone);
        _netManager.RegisterNetMessage<MsgWinExists>(RxWinExists);
        _netManager.RegisterNetMessage<MsgWinGet>(RxWinGet);
        _netManager.RegisterNetMessage<MsgMeasureText>(RxMeasureText);
        _netManager.RegisterNetMessage<MsgLink>(RxLink);
        _netManager.RegisterNetMessage<MsgFtp>(RxFtp);
        _netManager.RegisterNetMessage<MsgLoadInterface>(RxLoadInterface);
        _netManager.RegisterNetMessage<MsgAckLoadInterface>();
        _netManager.RegisterNetMessage<MsgUpdateClientInfo>(RxUpdateClientInfo);
        _clyde.OnWindowFocused += OnWindowFocused;
        _uploads = new FileUploads(this);
        BugReporter = new BugReporter(this);
        OpenDreamMenu = new OpenDreamMenu(this);
        _ = new PerfDisplay(this);
    }

    private void RunOnMainThread(Action callback) {
        _taskManager.RunOnMainThread(() => {
            try {
                callback();
            } catch (Exception e) {
                _sawmill.Error($"Exception while handling interface network message on the main thread: {e}");
            }
        });
    }

    private void RunOnMainThread(Func<Task> callback) {
        _taskManager.RunOnMainThread(() => {
            _ = RunAsyncCallback(callback);
        });
    }

    private async Task RunAsyncCallback(Func<Task> callback) {
        try {
            await callback();
        } catch (Exception e) {
            _sawmill.Error($"Exception while handling interface network message on the main thread: {e}");
        }
    }

    private void RxUpdateStatPanels(MsgUpdateStatPanels message) {
        RunOnMainThread(() => DefaultInfo?.UpdateStatPanels(message));
    }

    private void RxSelectStatPanel(MsgSelectStatPanel message) {
        var statPanel = message.StatPanel;
        RunOnMainThread(() => DefaultInfo?.SelectStatPanel(statPanel));
    }

    /// <summary>A tick's output() text and sounds, each to its own handler in order</summary>
    private void RxBatch(MsgBatch batch) {
        foreach (var message in batch.Messages)
            _netManager.DispatchLocalNetMessage(message);
    }

    /// <summary>Number of output() messages received, for the test probe</summary>
    public long OutputsReceived { get; private set; }

    private void RxOutput(MsgOutput pOutput) {
        OutputsReceived++;
        var control = pOutput.Control;
        var value = pOutput.Value;
        RunOnMainThread(() => Output(control, value));
    }

    private void RxAlert(MsgAlert message) {
        var title = message.Title;
        var body = message.Message;
        var button1 = message.Button1;
        var button2 = message.Button2;
        var button3 = message.Button3;
        var promptId = message.PromptId;

        RunOnMainThread(() => OpenAlert(
            title,
            body,
            button1, button2, button3,
            (responseType, response) => OnPromptFinished(promptId, responseType, response)));
    }

    public void OpenAlert(string title, string message, string button1, string? button2, string? button3, Action<DreamValueType, object?>? onClose) {
        var alert = new AlertWindow(
            title,
            message,
            button1, button2, button3,
            onClose);

        ShowPrompt(alert);
    }

    private void RxPrompt(MsgPrompt pPrompt) {
        var types = pPrompt.Types;
        var title = pPrompt.Title;
        var message = pPrompt.Message;
        var defaultValue = pPrompt.DefaultValue;
        var promptId = pPrompt.PromptId;

        void OnPromptClose(DreamValueType responseType, object? response) {
            OnPromptFinished(promptId, responseType, response);
        }

        RunOnMainThread(() => Prompt(types, title, message, defaultValue, OnPromptClose));
    }

    private void RxPromptList(MsgPromptList pPromptList) {
        var title = pPromptList.Title;
        var message = pPromptList.Message;
        var defaultValue = pPromptList.DefaultValue;
        var canCancel = pPromptList.CanCancel;
        var values = pPromptList.Values;
        var promptId = pPromptList.PromptId;

        RunOnMainThread(() => {
            var prompt = new ListPrompt(
                title,
                message,
                defaultValue,
                canCancel,
                values,
                (responseType, response) => OnPromptFinished(promptId, responseType, response)
            );

            ShowPrompt(prompt);
        });
    }

    private void RxBrowse(MsgBrowse pBrowse) {
        var window = pBrowse.Window;
        var htmlSource = pBrowse.HtmlSource;
        var bodyData = pBrowse.BodyData;
        var size = pBrowse.Size;
        var file = pBrowse.File;
        var display = pBrowse.Display;
        var titlebar = pBrowse.Titlebar;
        var canClose = pBrowse.CanClose;
        var canResize = pBrowse.CanResize;
        var canMinimize = pBrowse.CanMinimize;

        if (display && window != null && (htmlSource != null || bodyData != null))
            _pendingBrowseWindows.Add(window);

        RunOnMainThread(() => Browse(window, htmlSource, bodyData, size, file, display, titlebar, canClose, canResize, canMinimize));
    }

    private void Browse(string? windowId, string? htmlSource, byte[]? bodyData, Vector2i size, string? fileName = null, bool display = true, bool? titlebar = null, bool? canClose = null, bool? canResize = null, bool? canMinimize = null) {
        BrowseInternal(windowId, htmlSource, bodyData, size, fileName, display, titlebar, canClose, canResize, canMinimize);
    }

    private void BrowseInternal(string? windowId, string? htmlSource, byte[]? bodyData, Vector2i size, string? fileName = null, bool display = true, bool? titlebar = null, bool? canClose = null, bool? canResize = null, bool? canMinimize = null) {
        var referencedElement = (windowId != null) ? FindElementWithId(windowId) : DefaultWindow;

        if (htmlSource == null && bodyData == null && referencedElement != null) {
            // Closing the referenced window or browser
            if (referencedElement is ControlWindow window) {
                if (windowId != null && _browsePopups.TryGetValue(windowId, out var popup)) {
                    // The popup stays, hidden, and a later browse() to this id shows it again. On BYOND the window
                    // goes, with the controls that winset put in it: TGUI's map of a camera tablet stayed and drew a
                    // black box over the next TGUI page in this window. The hidden page gets no unload to remove it.
                    foreach (var child in window.ChildControls.ToArray()) {
                        if (child != popup.Browser)
                            window.RemoveChild(child);
                    }

                    popup.Hide();
                    return;
                } else {
                    window.CloseChildWindow();
                }
            } else if (referencedElement is ControlBrowser browser) {
                // TODO: What does "closing" the browser mean? Redirect to a blank page or remove the control entirely?
                browser.SetFileSource(null);
            }

            if (windowId != null)
                _pendingBrowseWindows.Remove(windowId);
            if (windowId != null)
                _knownBrowseWindows.Remove(windowId);
            if (windowId != null)
                _browsePopups.Remove(windowId);
        } else if (htmlSource != null || bodyData != null) {
            var htmlFileName = fileName ?? $"browse_{windowId}_{_random.Next()}.html"; // TODO: Possible collisions
            var cacheFile = bodyData != null
                ? _dreamResource.CreateCacheFile(htmlFileName, bodyData)
                : _dreamResource.CreateCacheFile(htmlFileName, htmlSource!);
            if (!display) {
                if (windowId != null) {
                    _pendingBrowseWindows.Remove(windowId);
                    _knownBrowseWindows.Remove(windowId);
                    _browsePopups.Remove(windowId);
                }

                return;
            }

            ControlBrowser? outputBrowser = referencedElement as ControlBrowser;

            if (outputBrowser == null) {
                if (referencedElement is ControlWindow window) {
                    outputBrowser = null;
                    // These options apply to skin windows too, like in BYOND. tgui's say box relies on it.
                    if (window.WindowDescriptor is { IsPane.Value: false, IsDefault.Value: false } descriptor) {
                        descriptor.TitleBar = new DMFPropertyBool(titlebar ?? descriptor.TitleBar.Value);
                        descriptor.CanClose = new DMFPropertyBool(canClose ?? descriptor.CanClose.Value);
                        descriptor.CanMinimize = new DMFPropertyBool(canMinimize ?? descriptor.CanMinimize.Value);
                        window.UpdateTitleBar();
                    }

                    // Find a browser within this window
                    foreach (var childControl in window.ChildControls) {
                        if (childControl is not ControlBrowser browser)
                            continue;

                        outputBrowser = browser;
                        break;
                    }
                } else if (windowId != null) {
                    // Creating a new popup
                    var popup = new BrowsePopup(windowId, size);
                    popup.Closed += () => {
                        Windows.Remove(windowId);
                        _pendingBrowseWindows.Remove(windowId);
                        _knownBrowseWindows.Remove(windowId);
                        _browsePopups.Remove(windowId);
                    };

                    outputBrowser = popup.Browser;
                    _knownBrowseWindows.Add(windowId);
                    _browsePopups[windowId] = popup;
                    Windows.Add(windowId, popup.WindowElement);
                    popup.ApplyOptions(titlebar, canClose, canResize, canMinimize);
                    popup.Open();
                }
            }

            if (windowId != null && _browsePopups.TryGetValue(windowId, out var targetPopup)) {
                // A popup that is used again keeps its size, but takes the new options
                targetPopup.Reopen(size);
                targetPopup.ApplyOptions(titlebar, canClose, canResize, canMinimize);
                targetPopup.PageSent();
            }

            if (outputBrowser == null) {
                if (windowId != null) {
                    _pendingBrowseWindows.Remove(windowId);
                    _knownBrowseWindows.Remove(windowId);
                    _browsePopups.Remove(windowId);
                }

                _sawmill.Error($"Failed to find a browser element in window \"{windowId}\" to browse()");
                return;
            }

            outputBrowser.SetFileSource(cacheFile);
        }
    }

    private void RxWinSet(MsgWinSet message) {
        var controlId = message.ControlId;
        var winsetParams = message.Params;
        RunOnMainThread(() => WinSetFromServer(controlId, winsetParams));
    }

    // Above 0 while a winset or command of the server or a page runs: see WinSetFromServer
    private int _serverCommandDepth;

    public void WinSetFromServer(string? controlId, string winsetParams) {
        _serverCommandDepth++;
        try {
            WinSet(controlId, winsetParams);
        } finally {
            _serverCommandDepth--;
        }
    }

    public void RunServerCommand(string command, NetEntity? atomContext = null, string? atomRefContext = null) {
        _serverCommandDepth++;
        try {
            RunCommand(command, atomContext: atomContext, atomRefContext: atomRefContext);
        } finally {
            _serverCommandDepth--;
        }
    }

    /// <summary>The bug report tool (.bugreport, Ctrl+Shift+F12, the OpenDream menu)</summary>
    public BugReporter BugReporter { get; private set; } = default!;
    private FileUploads _uploads = default!;

    /// <summary>The client's own menu (ids opendream, opendream_...)</summary>
    public OpenDreamMenu OpenDreamMenu { get; private set; } = default!;

    /// <summary>The main window's is-fullscreen. A harness test client (opendream.test_window_kept) keeps its window.</summary>
    public bool MainFullscreen { get; private set; }

    public void SetMainFullscreen(bool fullscreen) {
        if (fullscreen == MainFullscreen)
            return;

        MainFullscreen = fullscreen;
        if (_cfg.GetCVar(OpenDreamCVars.TestWindowKept)) {
            TestFullscreenResize(fullscreen);
            return;
        }

        HoldWingetsForMainResize(null);
        // Borderless on the window's screen (SDL); the old size and place come back after
        MainWindowMode.Set(_cfg, fullscreen ? WindowMode.Fullscreen : WindowMode.Windowed);
    }

    // UI-45: a winset that resizes the main window (is-fullscreen, size) takes effect some frames later, on the window
    // thread (a fullscreen switch more so). The games read the sizes at once after it (tg fit_viewport): wingets wait
    // until the window has its new size and the UI is laid out at it, or MainResizeWaitMs.
    private const double MainResizeWaitMs = 1500;
    private (Vector2i From, Vector2i? To, TimeSpan Until)? _mainResizeHold;
    private bool _resizeHeldLastFrame;

    /// <summary>Hold winget answers until the main window's size changes (or becomes `to`)</summary>
    public void HoldWingetsForMainResize(Vector2i? to) {
        var size = _clyde.MainWindow.Size;
        if (to == size)
            return;
        _mainResizeHold = (size, to, _timing.RealTime + TimeSpan.FromMilliseconds(MainResizeWaitMs));
    }

    /// <summary>Whether wingets wait for a main window resize; ends the wait when the size came or the time is up</summary>
    private bool MainResizeHeld() {
        if (_mainResizeHold is not var (from, to, until))
            return false;

        var size = _clyde.MainWindow.Size;
        var came = size != from || size == to;
        if (!came && _timing.RealTime < until)
            return true;

        if (!came)
            _sawmill.Info($"Main window resize did not come in {MainResizeWaitMs} ms (still {size}): wingets answered");
        _mainResizeHold = null;
        return false;
    }

    private Vector2i? _testWindowedSize;
    private Vector2i? _testResizeTo;
    private int _testResizeFrames;

    /// <summary>Test (opendream.test_fullscreen_size): the probe client's OS window takes a size for fullscreen,
    /// opendream.test_fullscreen_delay frames later</summary>
    private void TestFullscreenResize(bool fullscreen) {
        var setting = _cfg.GetCVar(OpenDreamCVars.TestFullscreenSize);
        if (string.IsNullOrEmpty(setting))
            return;

        var main = _clyde.MainWindow;
        Vector2i to;
        if (fullscreen) {
            _testWindowedSize ??= main.Size;
            to = (Vector2i)new DMFPropertySize(setting).Vector;
        } else if (_testWindowedSize is { } old) {
            to = old;
            _testWindowedSize = null;
        } else {
            return;
        }

        HoldWingetsForMainResize(null);
        _testResizeTo = to;
        _testResizeFrames = _cfg.GetCVar(OpenDreamCVars.TestFullscreenDelay);
        TestResizeStep();
    }

    private void TestResizeStep() {
        if (_testResizeTo is not { } to)
            return;
        if (_testResizeFrames-- > 0)
            return;

        _testResizeTo = null;
        _clyde.MainWindow.Size = to;
    }

    /// <summary>The menu with this id; made (shown in no window) if the skin has none</summary>
    internal InterfaceMenu GetOrMakeMenu(string id) {
        if (!Menus.TryGetValue(id, out var menu))
            LoadDescriptor(new MenuDescriptor(id));
        return Menus[id];
    }

    private void RxWinClone(MsgWinClone message) {
        var controlId = message.ControlId;
        var cloneId = message.CloneId;
        RunOnMainThread(() => WinClone(controlId, cloneId));
    }

    private void RxWinExists(MsgWinExists message) {
        var controlId = message.ControlId;
        var promptId = message.PromptId;

        RunOnMainThread(() => {
            InterfaceElement? element = FindElementWithId(controlId);
            bool browseWindow = _pendingBrowseWindows.Contains(controlId) || _knownBrowseWindows.Contains(controlId);
            bool pendingBrowseWindow = element == null && browseWindow;

            // A browse() popup is a MAIN window, and "popup.browser" is its browser
            // The popup's own window element has no type, so the popup comes first
            string? popupType = null;
            if (_browsePopups.ContainsKey(controlId))
                popupType = "MAIN";
            else if (controlId.EndsWith(".browser", StringComparison.Ordinal) && _browsePopups.ContainsKey(controlId[..^".browser".Length]))
                popupType = "BROWSER";

            MsgPromptResponse response = new() {
                PromptId = promptId,
                Type = DreamValueType.Text,
                Value = popupType ?? element?.TypeName ?? (pendingBrowseWindow ? "MAIN" : string.Empty)
            };

            OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
            _netManager.ClientSendMessage(response);
        });
    }

    // Wingets wait for the UI to lay out first: a winget queued in one frame is answered in the frame after the next
    private List<Action> _wingetsDue = new(), _wingetsQueued = new();

    private void RxWinGet(MsgWinGet message) {
        var controlId = message.ControlId;
        var queryValue = message.QueryValue;
        var promptId = message.PromptId;

        // Run this later to ensure any pending UI measurements have occured
        RunOnMainThread(() => _wingetsQueued.Add(() => {
            // Always answer, or the server waits for the reply forever
            string value;
            try {
                value = WinGet(controlId, queryValue, forceSnowflake:true);
            } catch (Exception e) {
                _sawmill.Error($"Error in winget of \"{queryValue}\" on \"{controlId}\": {e}");
                value = string.Empty;
            }

            MsgPromptResponse response = new() {
                PromptId = promptId,
                Type = DreamValueType.Text,
                Value = value
            };

            OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
            _netManager.ClientSendMessage(response);
        }));
    }

    private void RxMeasureText(MsgMeasureText message) {
        var promptId = message.PromptId;
        // The style argument is a whole declaration block rather than a class name, so it
        // is wrapped as one before measuring; DM passes null for it far more often.
        var text = string.IsNullOrEmpty(message.Style)
            ? message.Text
            : $"<span style='{message.Style}'>{message.Text}</span>";
        var width = message.Width;

        RunOnMainThread(() => {
            // Measuring has to agree with drawing, so it reads the same map styling the
            // view does rather than the renderer's bare defaults.
            if (DefaultMap is {} map) {
                _mapTextRenderer.SetMapStyle(map.MapDescriptor.Style.Value,
                    map.MapDescriptor.FontFamily.Value, (int)map.MapDescriptor.FontSize.Value);
            }

            _mapTextRenderer.MeasureWhenReady(text, width, size => {
                OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
                _netManager.ClientSendMessage(new MsgPromptResponse {
                    PromptId = promptId,
                    Type = DreamValueType.Text,
                    Value = $"{size.X}x{size.Y}"
                });
            });
        });
    }

    private void RxLink(MsgLink message) {
        var url = message.Url;
        RunOnMainThread(() => Link(url));
    }

    private void Link(string url) {
        Uri uri;
        try {
            uri = new Uri(url);
        } catch (Exception e) {
            _sawmill.Error($"Received link \"{url}\" which failed to parse as a valid URI: {e.Message}");
            return;
        }

        // TODO: This can be a topic call

        if (uri.Scheme is "http" or "https") {
            _uriOpener.OpenUri(url);
        } else if (uri.Scheme is "ss14" or "ss14s") {
            if (_gameController.LaunchState.FromLauncher)
                _gameController.Redial(url, "link() used to connect to another server.");
            else
                _sawmill.Warning("link() only supports connecting to other servers when utilizing the launcher. Ignoring.");
        } else {
            _sawmill.Warning($"Received link \"{url}\" which is not supported. Ignoring.");
        }
    }

    private void RxFtp(MsgFtp message) {
        var resourceId = message.ResourceId;
        _dreamResource.LoadResourceAsync<DreamResource>(resourceId, resource => {
            RunOnMainThread(async () => {
                // TODO: Default the filename to message.SuggestedName
                // RT doesn't seem to support this currently
                var tuple = await _fileDialogManager.SaveFile();
                if (tuple == null) // User cancelled
                    return;

                await using var file = tuple.Value.fileStream;
                resource.WriteTo(file);
            });
        });
    }

    private void RxLoadInterface(MsgLoadInterface message) {
        var interfaceText = message.InterfaceText;
        RunOnMainThread(() => LoadInterface(interfaceText));
    }

    private void LoadInterface(string? interfaceText) {
        if (interfaceText == null) {
            if (!_resourceManager.TryContentFileRead(DefaultInterfaceFile.CanonPath, out var defaultInterface)) {
                // Open an error message that disconnects from the server once closed
                OpenAlert(
                    "Error",
                    "The server did not provide an interface and there is no default interface in the resources folder.",
                    "Ok", null, null,
                    (_, _) => _client.DisconnectFromServer("No interface to use"));

                return;
            }

            using var defaultInterfaceReader = new StreamReader(defaultInterface);
            interfaceText = defaultInterfaceReader.ReadToEnd();
        }

        LoadInterfaceFromSource(interfaceText);
        _netManager.ClientSendMessage(new MsgAckLoadInterface());
    }

    private void RxUpdateClientInfo(MsgUpdateClientInfo msg) {
        var iconSize = msg.IconSize;
        var view = msg.View;
        var mapFormat = msg.MapFormat;
        var showPopupMenus = msg.ShowPopupMenus;
        var cursorResource = msg.CursorResource;
        var fps = msg.Fps;
        var clientColor = msg.ClientColor;
        var mob = msg.Mob;
        var pixelEntity = msg.PixelEntity;
        var (mobType, worldName, serverCommit, serverVersion) = (msg.MobType, msg.WorldName, msg.ServerCommit, msg.ServerVersion);

        RunOnMainThread(() => {
            ClientInfoReceived++;
            CursorResource = cursorResource;
            MobType = mobType;
            WorldName = worldName;
            ServerCommit = serverCommit;
            ServerVersion = serverVersion;
            ClientColor = clientColor;
            Mob = mob;
            _pixelEntity = pixelEntity;
            // BYOND draws at client.fps, so a game asking for 60 doesn't render 240 frames on a 240Hz monitor
            _clientFps = fps;
            ApplyFrameCap();
            UpdateClientInfo(iconSize, view, mapFormat, showPopupMenus, cursorResource);
        });
    }

    /// <summary>Count of client info messages received (for tests)</summary>
    public int ClientInfoReceived { get; private set; }
    /// <summary>client.mouse_pointer_icon's resource id as the server sent it, 0 for none</summary>
    public int CursorResource { get; private set; }

    /// <summary>client.fps as the server sent it; 0 until then (no cap)</summary>
    private int? _clientFps;

    /// <summary>client.fps as the server sent it (null before the first client info)</summary>
    public int? ClientFps => _clientFps;
    /// <summary>Info for bug reports, like the mob's type, world.name and the server's version</summary>
    public string MobType { get; private set; } = string.Empty;
    public string WorldName { get; private set; } = string.Empty;
    public string ServerCommit { get; private set; } = string.Empty;
    public string ServerVersion { get; private set; } = string.Empty;
    public EntityUid PixelEntity => _entityManager.GetEntity(_pixelEntity);

    /// <summary>The frame cap: client.fps, or with client.fps 0 the world's fps (BYOND), not the display's rate</summary>
    private void ApplyFrameCap() {
        if (_clientFps == null)
            return;

        _gameController.ContentMaxFps = _clientFps > 0 ? _clientFps.Value : _cfg.GetCVar(Robust.Shared.CVars.NetTickrate);
        DreamIcon.FrameTicks = TimeSpan.TicksPerSecond / Math.Max(_gameController.ContentMaxFps, 1);
    }

    private void UpdateClientInfo(int iconSize, ViewRange view, MapFormat mapFormat, bool showPopupMenus, int cursorResource) {
        IconSize = iconSize;
        View = view;
        MapFormat = mapFormat;
        ShowPopupMenus = showPopupMenus;
        if (cursorResource != 0)
            _dreamResource.LoadResourceAsync<DMIResource>(cursorResource, resource => {
                RunOnMainThread(() => {
                    //TODO should trigger a cursor update immediately
                    Cursors = new(_clyde, resource);
                });
            });
        else {
            Cursors = new(_clyde); //reset to default
        }
    }

    private void ShowPrompt(PromptWindow prompt) {
        prompt.Owner = _clyde.MainWindow;
        if (MainFullscreen) {
            ShowPromptInClient(prompt);
            return;
        }

        prompt.Show();
    }

    /// <summary>
    /// UI-45: while the main window is fullscreen, an input() / alert() prompt is drawn inside it with a title bar of
    /// its own, centred, over the map and popups: no second OS window (as the say box, UI-38). Not moved if
    /// fullscreen changes while it is open.
    /// </summary>
    private void ShowPromptInClient(PromptWindow prompt) {
        var title = new Label {
            Text = prompt.Title, FontColorOverride = Robust.Shared.Maths.Color.White, Margin = new Thickness(8, 3, 8, 3)
        };
        var bar = new PanelContainer {
            PanelOverride = new StyleBoxFlat(Robust.Shared.Maths.Color.FromHex("#202020")), Children = { title }
        };
        var box = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, Children = { bar } };
        var host = new PanelContainer {
            PanelOverride = new StyleBoxFlat(PromptWindow.DialogFace), MouseFilter = Control.MouseFilterMode.Stop,
            Children = { box }
        };
        prompt.EmbedParent = box;
        if (prompt.EmbedParent == null) { // An engine with no embedded OS windows (launcher build)
            prompt.Show();
            return;
        }

        prompt.Closed += () => host.Orphan();
        _uiManager.WindowRoot.AddChild(host);
        prompt.Show();
        host.Measure(new System.Numerics.Vector2(float.PositiveInfinity, float.PositiveInfinity));
        var place = (_uiManager.WindowRoot.Size - host.DesiredSize) / 2;
        LayoutContainer.SetPosition(host, System.Numerics.Vector2.Max(place, System.Numerics.Vector2.Zero));
    }

    /// <inheritdoc/>
    public Vector2 CameraPan { get; private set; }

    /// <inheritdoc/>
    public Vector2 ClientPixelOffset { get; private set; }

    /// <inheritdoc/>
    public Vector2 ClientPixelShake { get; private set; }

    private NetEntity _pixelEntity = NetEntity.Invalid;

    /// <summary>client.pixel_x/y (and w/z) in tiles, as animated now. They move the view, not the screen objects.</summary>
    private Vector2 GetClientPixelOffset() {
        ClientPixelShake = Vector2.Zero;
        if (!_pixelEntity.IsValid() || !_entityManager.TryGetEntity(_pixelEntity, out var uid) ||
            !_entityManager.TryGetComponent<DMISpriteComponent>(uid, out var sprite) ||
            sprite.Icon.Appearance is not { } appearance || IconSize <= 0)
            return Vector2.Zero;

        var offset = appearance.GetTotalPixelOffset(MapFormat);
        if (sprite.Icon.Animating && sprite.Icon.SettledAppearance is { } settled) {
            var shake = offset - settled.GetTotalPixelOffset(MapFormat);
            ClientPixelShake = new Vector2(shake.X, shake.Y) / IconSize;
        }

        return new Vector2(offset.X, offset.Y) / IconSize;
    }

    /// <summary>
    /// How far the camera sits from the eye, in tiles.
    ///
    /// BYOND stops following the eye once the whole map fits on screen: it centres the
    /// map in the viewport instead. A map bigger than the view is never clamped - walk
    /// to its edge and you see the void past it - so this only ever moves on a map
    /// smaller than the view, and is exactly zero on a station-sized one.
    /// </summary>
    private void UpdateCameraPan(IEye eye) {
        var pan = Vector2.Zero;

        // Entity systems do not exist until a game is entered, and this runs from the
        // very first frame - so resolve them tentatively rather than throwing the whole
        // frame update away, which would leave the viewport with no eye at all.
        // Not kept: a reconnect makes new systems, and the old ones found no grid (no centring after a reconnect).
        if (!_entitySystemManager.TryGetEntitySystem(out _transformSystem))
            return;
        if (!_entitySystemManager.TryGetEntitySystem(out _mapSystem))
            return;

        var attached = _playerManager.LocalSession?.AttachedEntity;
        if (attached is {} uid && _entityManager.TryGetComponent<TransformComponent>(uid, out var transform)) {
            var coords = _transformSystem.GetMapCoordinates(uid, transform);
            // A level on another level's map (a shuttle) is not the DM map: no pan. Where grids overlap, the one the
            // player is on.
            var found = _mapSystem.TryFindGridAt(coords, out var gridUid, out var grid);
            if (found && transform.GridUid is { } own && own != gridUid)
                found = _entityManager.TryGetComponent(gridUid = own, out grid);
            if (found && _entitySystemManager.GetEntitySystem<DreamLevelSystem>().IsHosted(gridUid))
                found = false;
            if (found && grid != null) {
                var bounds = grid.LocalAABB;
                var eyeTile = _mapSystem.WorldToTile(gridUid, grid, coords.Position);

                pan = new Vector2(
                    PanAxis(bounds.Left, bounds.Right, eyeTile.X, View.Width),
                    PanAxis(bounds.Bottom, bounds.Top, eyeTile.Y, View.Height));
            }
        }

        CameraPan = pan;
        ClientPixelOffset = GetClientPixelOffset();

        // Centre the camera on the whole displayed region, which is wider than the view when
        // screen objects sit outside it. CameraPan leaves this out: only the view shows the world.
        var displayed = DefaultMapBounds;
        eye.Offset = pan + ClientPixelOffset + new Vector2(
            (displayed.Left + displayed.Right - View.Width) / 2f,
            (displayed.Bottom + displayed.Top - View.Height) / 2f);
    }

    /// <summary>
    /// The offset that centres a map smaller than the view, in tiles. Zero when the map
    /// is the larger of the two, which is the only case a real station map ever hits.
    /// </summary>
    private static float PanAxis(float mapMin, float mapMax, int eyeTile, int viewSize) {
        if (mapMax - mapMin > viewSize)
            return 0f;

        // Centred exactly, half a tile at a time: BYOND splits an odd number of spare
        // rows evenly rather than rounding the map to a tile boundary.
        return (mapMin + mapMax) / 2f - (eyeTile + 0.5f);
    }

    /// <summary>Where a reconnect goes once the client has left the server</summary>
    private (string Host, ushort Port)? _reconnectTo;

    /// <summary>The server of the last connection: .reconnect after the connection was lost goes there</summary>
    private (string Host, ushort Port)? _lastServer;

    public bool RebootReconnecting { get; private set; }
    private TimeSpan _rebootGiveUpAt, _rebootNextTry;
    private static readonly TimeSpan RebootWaitMax = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan RebootTryEvery = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The server left for a world.Reboot() (the reason of the disconnect says so): join it again, a try each 2 s for
    /// at most 3 minutes, with the same name. A shutdown(), kick or ban gives another reason: no reconnect.
    /// </summary>
    public bool StartRebootReconnect() {
        if (_client.LastDisconnectReason?.Contains(ServerReboot.DisconnectReason) is not true || _lastServer == null)
            return false;

        _sawmill.Info($"The server is rebooting ({_client.LastDisconnectReason}): joining it again when it is back");
        RebootReconnecting = true;
        _rebootGiveUpAt = _timing.RealTime + RebootWaitMax;
        _rebootNextTry = _timing.RealTime + TimeSpan.FromSeconds(1);
        return true;
    }

    /// <param name="joinFailed">Set after a failed join. The network is still in use then and can't be reset.</param>
    public void StopRebootReconnect(bool joinFailed = false) {
        if (!RebootReconnecting)
            return;

        RebootReconnecting = false;
        if (!joinFailed && _client.RunLevel == ClientRunLevel.Connecting)
            _client.DisconnectFromServer("Reconnect stopped");
        IoCManager.Resolve<Robust.Client.State.IStateManager>().RequestStateChange<OpenDreamClient.States.MainMenu.MainMenuState>();
    }

    private void RebootReconnectStep() {
        if (!RebootReconnecting || _client.RunLevel != ClientRunLevel.Initialize || _timing.RealTime < _rebootNextTry)
            return;

        if (_timing.RealTime >= _rebootGiveUpAt) {
            _sawmill.Warning($"The server did not come back within {RebootWaitMax.TotalMinutes} minutes: reconnect stopped");
            StopRebootReconnect();
            return;
        }

        _rebootNextTry = _timing.RealTime + RebootTryEvery;
        var (host, port) = _lastServer!.Value;
        _client.ConnectToServer(host, port);
    }

    /// <summary>A .quit before this time is the second half of a relaunch: this client stays (see Reconnect)</summary>
    private TimeSpan _relaunchQuitUntil;

    /// <summary>When a .quit shuts the client down</summary>
    private TimeSpan? _quitAt;

    /// <summary>
    /// Leaves the server and joins it (or the address given) again in this client: .reconnect, and a page that
    /// goes to byond://address (tgchat's relaunch button: BYOND starts a new client there, then the page sends
    /// .quit to the old one). A .quit just after a relaunch is ignored, so the client does not exit.
    /// </summary>
    public void Reconnect(string? address, bool relaunch) {
        string host;
        int port;
        if (address != null) {
            var colon = address.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(address[(colon + 1)..], out port)) {
                _sawmill.Warning($"Cannot connect to \"{address}\": no port");
                return;
            }

            host = address[..colon];
        } else if (_netManager.ServerChannel?.RemoteEndPoint is { } endPoint) {
            host = endPoint.Address.ToString();
            port = endPoint.Port;
        } else if (_lastServer is var (lastHost, lastPort)) {
            host = lastHost;
            port = lastPort;
        } else {
            _sawmill.Warning("Cannot reconnect: no server joined yet");
            return;
        }

        if (relaunch)
            _relaunchQuitUntil = _timing.RealTime + TimeSpan.FromSeconds(5);
        _reconnectTo = (host, (ushort)port);
        if (_client.RunLevel >= ClientRunLevel.Connecting)
            _client.DisconnectFromServer(relaunch ? "Relaunch" : "Reconnect");
    }

    public void FrameUpdate(FrameEventArgs frameEventArgs) {
        if (_quitAt is { } quitAt && _timing.RealTime >= quitAt) {
            _quitAt = null;
            if (_timing.RealTime < _relaunchQuitUntil)
                _sawmill.Info(".quit with a relaunch: the client stays and joins again");
            else
                _gameController.Shutdown(".quit used");
        }

        if (_reconnectTo is var (reconnectHost, reconnectPort) && _client.RunLevel < ClientRunLevel.Connecting) {
            _reconnectTo = null;
            _client.ConnectToServer(reconnectHost, reconnectPort);
        }

        RebootReconnectStep();
        TestResizeStep();
        var held = MainResizeHeld();
        if (held || _resizeHeldLastFrame) {
            // Held, or the size just came: they wait a frame more, for the UI laid out at the new size
            _wingetsQueued.InsertRange(0, _wingetsDue);
            _wingetsDue.Clear();
        } else if (_wingetsDue.Count > 0) {
            foreach (var winget in _wingetsDue)
                winget();
            _wingetsDue.Clear();
        }

        _resizeHeldLastFrame = held;
        (_wingetsDue, _wingetsQueued) = (_wingetsQueued, _wingetsDue);

        var currentEye = _eyeManager.CurrentEye;
        UpdateCameraPan(currentEye);

        foreach (ControlWindow window in Windows.Values) {
            foreach (InterfaceControl control in window.ChildControls) {
                if (control is ControlMap { Viewport.Visible: true } controlMap)
                    controlMap.Viewport.Eye = currentEye;
            }

            window.SyncHost();
            window.UpdatePageGeometry();
        }

        foreach (var popup in _browsePopups.Values) {
            popup.ProcessNativeDrag();
        }

        OpenDreamMenu.FrameUpdate();
        PromptTestHook.FrameUpdate(frameEventArgs.DeltaSeconds, _cfg, _resourceManager);
        TestProbeHook.FrameUpdate(frameEventArgs.DeltaSeconds, _cfg, _resourceManager, this,
            IoCManager.Resolve<IOverlayManager>(), _entitySystemManager);
    }

    public InterfaceElement? FindElementWithId(string id) {
        string[] split = id.Split(".");

        if (split.Length == 2) {
            string windowId = split[0];
            string elementId = split[1];
            ControlWindow? window = null;

            if (Windows.ContainsKey(windowId)) {
                window = Windows[windowId];
            } else if (Menus.TryGetValue(windowId, out var menu)) {
                if (menu.MenuElementsById.TryGetValue(elementId, out var menuElement))
                    return menuElement;
            } else if(MacroSets.TryGetValue(windowId, out var macroSet)) {
                if (macroSet.Macros.TryGetValue(elementId, out var macroElement))
                    return macroElement;
            }

            if (window != null) {
                foreach (InterfaceControl element in window.ChildControls) {
                    if (element.Id.Value == elementId) return element;
                }
            }
        } else {
            string elementId = split[0];

            // ":[type]" returns the default element of that type, or the first one
            if (elementId.StartsWith(':')) {
                var type = elementId[1..].ToLowerInvariant();
                switch (type) {
                    case "map":
                        return DefaultMap;
                    case "info":
                        return DefaultInfo;
                    case "window" or "main":
                        return DefaultWindow;
                    case "output":
                        return DefaultOutput;
                }

                foreach (ControlWindow window in Windows.Values) {
                    foreach (InterfaceControl element in window.ChildControls) {
                        if (element.Type.Value.Equals(type, StringComparison.OrdinalIgnoreCase))
                            return element;
                    }
                }

                return null;
            }

            foreach (ControlWindow window in Windows.Values) {
                if (window.Id.Value == elementId)
                    return window;

                foreach (InterfaceControl element in window.ChildControls) {
                    if (element.Id.Value == elementId) return element;
                }
            }

            foreach (InterfaceMenu menu in Menus.Values) {
                if (menu.Id.Value == elementId)
                    return menu;

                if (menu.MenuElementsById.TryGetValue(elementId, out var menuElement))
                    return menuElement;
            }

            foreach (var macroSet in MacroSets.Values) {
                if (macroSet.Id.Value == elementId)
                    return macroSet;

                if (macroSet.Macros.TryGetValue(elementId, out var macroElement))
                    return macroElement;
            }

            foreach (ControlWindow window in Windows.Values) {
                if (window.Id.Value.Equals(elementId, StringComparison.OrdinalIgnoreCase))
                    return window;

                foreach (InterfaceControl element in window.ChildControls) {
                    if (element.Id.Value.Equals(elementId, StringComparison.OrdinalIgnoreCase))
                        return element;
                }
            }
        }

        return null;
    }

    public void SaveScreenshot(bool openDialog) {
        // ReSharper disable once AsyncVoidLambda
        DefaultMap?.Viewport.Screenshot(async img => {
            //TODO: Support automatically choosing a location if openDialog == false
            var filters = new FileDialogFilters(new FileDialogFilters.Group("png"));
            var tuple = await _fileDialogManager.SaveFile(filters);
            if (tuple == null)
                return;

            await using var file = tuple.Value.fileStream;
            await img.SaveAsPngAsync(file);
        });
    }

    public void Prompt(DreamValueType types, string title, string message, string defaultValue, Action<DreamValueType, object?>? onClose) {
        PromptWindow? prompt = null;
        bool canCancel = (types & DreamValueType.Null) == DreamValueType.Null;

        if ((types & DreamValueType.Text) == DreamValueType.Text) {
            prompt = new TextPrompt(title, message, defaultValue, canCancel, onClose);
        } else if ((types & DreamValueType.Num) == DreamValueType.Num) {
            prompt = new NumberPrompt(title, message, defaultValue, canCancel, onClose);
        } else if ((types & DreamValueType.Message) == DreamValueType.Message) {
            prompt = new MessagePrompt(title, message, defaultValue, canCancel, onClose);
        } else if ((types & DreamValueType.Color) == DreamValueType.Color) {
            prompt = new ColorPrompt(title, message, defaultValue, canCancel, onClose);
        }

        var takesFile = FileUploads.TakesFile(types);
        if (prompt != null) {
            if (takesFile)
                ((InputWindow)prompt).AddFileButton(onPicked => _uploads.Pick(types, onPicked));
            ShowPrompt(prompt);
        } else if (takesFile) {
            _uploads.Pick(types, onClose);
        }
    }

    private void HandleBrowserOptions(string options) {
        foreach (string rawOption in DecodeBrowserOptions(options).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
            string option = rawOption.TrimStart('+', '-');

            switch (option) {
                // CEF already has page storage for the local browser origin, and OpenDream renders browser
                // chrome through its own controls instead of BYOND's browser toolbar.
                case "byondstorage":
                case "find":
                case "refresh":
                    break;
                default:
                    _sawmill.Error($"Unsupported browser-options winset \"{options}\"");
                    return;
            }
        }
    }

    private static string DecodeBrowserOptions(string options) {
        return options
            .Replace("%2c", ",", StringComparison.OrdinalIgnoreCase)
            .Replace("%2b", "+", StringComparison.OrdinalIgnoreCase)
            .Replace("%2d", "-", StringComparison.OrdinalIgnoreCase);
    }

    public void RunCommand(string fullCommand, bool repeating = false, NetEntity? atomContext = null, string? atomRefContext = null) {
        // Each line is a command
        if (fullCommand?.Contains('\n') == true) {
            foreach (var line in fullCommand.Split('\n')) {
                if (line.Length > 0)
                    RunCommand(line, repeating, atomContext, atomRefContext);
            }

            return;
        }

        switch (fullCommand) {
            case not null when fullCommand.StartsWith(".quit"):
                // A page's relaunch sends the server address and .quit at once, and the two can come in either
                // order: the quit waits a moment, and a relaunch in that time keeps the client
                _quitAt ??= _timing.RealTime + TimeSpan.FromSeconds(0.3);
                break;

            case not null when fullCommand.StartsWith(".reconnect"):
                Reconnect(null, false);
                break;

            case not null when fullCommand.StartsWith(".screenshot"):
                string[] split = fullCommand.Split(" ");
                SaveScreenshot(split.Length == 1 || split[1] != "auto");
                break;

            case not null when fullCommand.StartsWith(".bugreport"):
                // Text after it is the issue title. Only the user starts a report, not the server or a page.
                BugReporter.Run(fullCommand.Substring(".bugreport".Length).Trim(), _serverCommandDepth > 0);
                break;

            case not null when fullCommand.StartsWith(".opendream "):
                OpenDreamMenu.Run(fullCommand.Substring(".opendream ".Length).Trim(), _serverCommandDepth > 0);
                break;

            case not null when fullCommand.StartsWith(".configure"):
                _sawmill.Warning(".configure command is not implemented");
                break;

            case not null when fullCommand.StartsWith(".winset"):
                // Everything after .winset, excluding the space and quotes
                string winsetParams = fullCommand.Substring(7); //clip .winset
                winsetParams = winsetParams.Trim(); //clip space
                if (winsetParams.StartsWith('"') && winsetParams.EndsWith('"'))
                    winsetParams = winsetParams.Substring(1, winsetParams.Length - 2); //clip quotes

                WinSet(null, winsetParams);
                break;

            case not null when fullCommand.StartsWith(".output"): {
                // .output control text: the text is the rest of the command, and may be empty
                string[] args = HandleEmbeddedWinget(null, fullCommand, out _).Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (args.Length < 2) {
                    _sawmill.Error(".output command was executed without a control");
                    break;
                }

                var text = args.Length > 2 ? args[2] : string.Empty;
                if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
                    text = text[1..^1];

                Output(args[1], text);
                break;
            }

            case not null when fullCommand.StartsWith(".sound"): {
                var soundCommandText = fullCommand[6..].Trim();
                if (!SoundCommandParser.TryParse(soundCommandText, out var soundCommand, out var error, atomContext, atomRefContext)) {
                    _sawmill.Error($".sound command failed: {error}");
                    break;
                }

                if (soundCommand.Stop) {
                    if (soundCommand.SoundData.Channel == 0)
                        _soundEngine.StopAllChannels();
                    else
                        _soundEngine.StopChannel(soundCommand.SoundData.Channel);
                } else if (soundCommand is { ResourcePath: not null, Format: not null }) {
                    _soundEngine.PlaySound(soundCommand.SoundData, soundCommand.Format.Value, soundCommand.ResourcePath);
                }

                break;
            }

            default:
                RunVerbCommand(fullCommand!, repeating, false);
                break;
        }
    }

    /// <inheritdoc/>
    public bool RunTypedCommand(string text) {
        if (text.StartsWith('.') || text.Contains('\n')) {
            RunCommand(text);
            return true;
        }

        return RunVerbCommand(text, false, true);
    }

    /// <summary>A verb with its arguments. False when it did not run.</summary>
    /// <param name="typed">From the command bar: the verb name and each atom name must be whole (BYOND)</param>
    private bool RunVerbCommand(string fullCommand, bool repeating, bool typed) {
        string[] argsRaw = fullCommand!.Split(' ', 2, StringSplitOptions.TrimEntries);
        string command = argsRaw[0].ToLowerInvariant(); // Case-insensitive

        if (!_entitySystemManager.TryGetEntitySystem(out ClientVerbSystem? verbSystem))
            return false;
        var ret = verbSystem.FindVerbWithCommandName(command, typed);
        if (ret is not var (verbId, verbSrc, verbInfo))
            return false;

        if (argsRaw.Length == 1) { // No args given; Let the verb system handle the possible prompting
            if (repeating) {
                verbSystem.StartRepeatingVerb(verbSrc, verbId);
            } else {
                verbSystem.ExecuteVerb(verbSrc, verbId);
            }
        } else { // Attempt to parse the given arguments
            // A command_text argument alone takes the rest of the line as it is
            var args = verbInfo.Arguments is [{ Types: DreamValueType.CommandText }]
                ? new List<string> { ExpandCommandEmbeds(fullCommand[(fullCommand.IndexOf(' ') + 1)..]) }
                : ParseCommandArguments(ExpandCommandEmbeds(argsRaw[1]));

            if (args.Count != verbInfo.Arguments.Length) {
                _sawmill.Error(
                    $"Attempted to call a verb with {verbInfo.Arguments.Length} argument(s) with only {args.Count}: {fullCommand}");
                return false;
            }

            var arguments = new object?[verbInfo.Arguments.Length];
            for (int i = 0; i < verbInfo.Arguments.Length; i++) {
                DreamValueType argumentType = verbInfo.Arguments[i].Types;
                // "as anything" (Goonstation's "as anything in list") and "as text|null" take the text as it is
                var takesText = argumentType == DreamValueType.Anything ||
                                (argumentType & (DreamValueType.Text | DreamValueType.Message | DreamValueType.CommandText)) != 0;

                if (argumentType is DreamValueType.Text or DreamValueType.Message or DreamValueType.CommandText) {
                    arguments[i] = args[i];
                } else if (FileUploads.TakesFile(argumentType) && !takesText) {
                    // Always let the player pick the file, since the command may come from the server or a page
                    if (args[i].Length > 0 || (argumentType & DreamValueType.Null) == 0)
                        arguments[i] = ClientVerbSystem.AskPlayer;
                } else if (argumentType == DreamValueType.Num) {
                    if (!float.TryParse(args[i], out var numArg)) {
                        _sawmill.Error(
                            $"Invalid number argument \"{args[i]}\"; ignoring command ({fullCommand})");
                        return false;
                    }

                    arguments[i] = numArg;
                } else if ((argumentType & (DreamValueType.Mob | DreamValueType.Obj)) != 0) {
                    if (verbSystem.FindAtomArgument(args[i], argumentType, typed) is { } atom) {
                        arguments[i] = atom;
                    } else if (takesText) {
                        arguments[i] = args[i];
                    } else {
                        _sawmill.Error($"No atom in view named \"{args[i]}\"; ignoring command ({fullCommand})");
                        return false;
                    }
                } else if ((argumentType & DreamValueType.Num) != 0 && float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) {
                    arguments[i] = num;
                } else if (takesText) {
                    arguments[i] = args[i];
                } else {
                    _sawmill.Error($"Parsing verb args of type {argumentType} is unimplemented; ignoring command ({fullCommand})");
                    return false;
                }
            }

            verbSystem.ExecuteVerb(verbSrc, verbId, arguments);
        }

        return true;
    }

    /// <summary>
    /// Puts the value of each [[element.property]] or [[element.property as format]] in a command.
    /// The default format is "arg", or "escaped" when the embed is all of a quoted string.
    /// In a quoted string, the value is escaped so it stays one argument, as in BYOND.
    /// </summary>
    private string ExpandCommandEmbeds(string command) {
        var result = new StringBuilder(command.Length);
        bool inString = false;
        for (int i = 0; i < command.Length; i++) {
            char c = command[i];
            if (c == '\\' && i + 1 < command.Length) {
                result.Append(c).Append(command[++i]);
                continue;
            }

            if (c == '"')
                inString = !inString;

            int end;
            if (c != '[' || i + 1 >= command.Length || command[i + 1] != '[' || (end = command.IndexOf("]]", i + 2, StringComparison.Ordinal)) == -1) {
                result.Append(c);
                continue;
            }

            string inner = command.Substring(i + 2, end - i - 2);
            string format = "arg";
            int asPos = inner.IndexOf(" as ", StringComparison.Ordinal);
            if (asPos >= 0) {
                format = inner[(asPos + 4)..].Trim();
                inner = inner[..asPos];
            } else if (inString && i > 0 && command[i - 1] == '"' && end + 2 < command.Length && command[end + 2] == '"') {
                format = "escaped";
            }

            string value = EmbedValue(inner, format);
            bool selfEscaped = format is "escaped" or "json-dm";
            result.Append(inString && !selfEscaped ? value.Replace("\\", "\\\\").Replace("\"", "\\\"") : value);
            i = end + 1;
        }

        return result.ToString();
    }

    /// <summary>
    /// The value of "element.property" in the format. The element id can have dots too ("window.element"),
    /// and so can the property ("size.x"). The longest element id that exists is used.
    /// </summary>
    private string EmbedValue(string path, string format) {
        for (int dot = path.LastIndexOf('.'); dot > 0; dot = path.LastIndexOf('.', dot - 1)) {
            if (FindElementWithId(path[..dot]) != null || _browsePopups.ContainsKey(path[..dot]))
                return WinGet(path[..dot], path[(dot + 1)..] + " as " + format);
        }

        return path.Contains('.') ? string.Empty : WinGet("", path + " as " + format);
    }

    /// <summary>Splits command arguments at spaces outside quotes. Quoted arguments lose their quotes and escapes.</summary>
    private static List<string> ParseCommandArguments(string text) {
        var args = new List<string>();
        var current = new StringBuilder();
        bool inString = false, hasArg = false;
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (inString) {
                if (c == '\\' && i + 1 < text.Length) {
                    current.Append(text[++i]);
                } else if (c == '"') {
                    inString = false;
                } else {
                    current.Append(c);
                }

                continue;
            }

            if (c == '"') {
                inString = true;
                hasArg = true;
            } else if (c == ' ') {
                if (hasArg)
                    args.Add(current.ToString());
                current.Clear();
                hasArg = false;
            } else {
                current.Append(c);
                hasArg = true;
            }
        }

        if (hasArg)
            args.Add(current.ToString());
        return args;
    }

    public void StopRepeatingCommand(string command) {
        string[] argsRaw = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        string parsedCommand = argsRaw[0].ToLowerInvariant(); // Case-insensitive

        if (!_entitySystemManager.TryGetEntitySystem(out ClientVerbSystem? verbSystem))
            return;
        var ret = verbSystem.FindVerbWithCommandName(parsedCommand);
        if (ret is not var (verbId, verbSrc, _))
            return;
        verbSystem.StopRepeatingVerb(verbSrc, verbId);
    }

    public string HandleEmbeddedWinget(string? controlId, string value, out bool hadWinget) {
        hadWinget = false;

        string result = value;
        int startPos = result.IndexOf("[[", StringComparison.Ordinal);
        while(startPos > -1){
            int endPos = result.IndexOf("]]", startPos, StringComparison.Ordinal);
            if(endPos == -1)
                break;
            string inner = result.Substring(startPos+2, endPos-startPos-2);
            if (inner == "*") { // Filled in by the control when it runs the command
                startPos = result.IndexOf("[[", endPos, StringComparison.Ordinal);
                continue;
            }

            string[] elementSplit = inner.Split('.');
            string innerControlId = controlId ?? "";
            if(elementSplit.Length > 1){
                innerControlId = (string.IsNullOrEmpty(innerControlId) ? "" : innerControlId+".")+string.Join(".", elementSplit[..^1]);
                inner = elementSplit[^1];
            }

            string innerResult = WinGet(innerControlId, inner);
            hadWinget = true;
            result = result.Substring(0, startPos) + innerResult + result.Substring(endPos+2);
            startPos = result.IndexOf("[[", startPos + innerResult.Length, StringComparison.Ordinal);
        }

        return result;
    }

    public void WinSet(string? controlId, string winsetParams) {
        DMFParser parser;
        try{
            var lexer = new DMFLexer(winsetParams, urlDecode: true);
            parser = new DMFParser(lexer, _serializationManager);
        } catch (Exception e) {
            _sawmill.Error($"Error parsing winset: {e}");
            return;
        }

        bool CheckParserErrors() {
            if (parser.Errors.Count <= 0)
                return false;

            foreach (string error in parser.Errors) {
                _sawmill.Error(error);
            }

            return true;
        }

        if (string.IsNullOrEmpty(controlId)) {
            List<DMFWinSet> winSets = parser.GlobalWinSet();

            if (CheckParserErrors())
                return;

            // id=abc overrides the elements of other winsets without an element
            string? elementOverride = winSets.FirstOrDefault(winSet => winSet.Element == null && winSet.Attribute == "id")?.Value;

            foreach (DMFWinSet winSet in winSets) {
                if (winSet.Attribute == "id") // This is used to set the target, not an actual winset
                    continue;

                string? elementId = winSet.Element ?? elementOverride;
                if (string.IsNullOrEmpty(elementId))
                    elementId = null;

                if (elementId == null) {
                    if (winSet.Attribute == "command") {
                        RunCommand(winSet.Value); // The command fills in its own embedded wingets
                    } else if (winSet.Attribute == "browser-options") {
                        HandleBrowserOptions(winSet.Value);
                    } else {
                        _sawmill.Error($"Invalid global winset \"{winsetParams}\"");
                    }
                } else {
                    if(winSet.TrueStatements is not null) {
                        InterfaceElement? conditionalElement = FindElementWithId(elementId);
                        if(conditionalElement is null)
                            _sawmill.Error($"Invalid element on ternary condition \"{elementId}\"");
                        else
                            if(conditionalElement.TryGetProperty(winSet.Attribute, out var conditionalCheckValue) && conditionalCheckValue.Equals(winSet.Value)) {
                                foreach(DMFWinSet statement in winSet.TrueStatements) {
                                    string statementElementId = statement.Element ?? elementId;
                                    InterfaceElement? statementElement = FindElementWithId(statementElementId);
                                    if (_browsePopups.TryGetValue(statementElementId, out var statementPopup)) {
                                        statementPopup.SetProperty(statement.Attribute, HandleEmbeddedWinget(statementElementId, statement.Value, out _));
                                    } else if(statementElement is not null) {
                                        statementElement.SetProperty(statement.Attribute, HandleEmbeddedWinget(statementElementId, statement.Value, out _), manualWinset: true);
                                    } else {
                                        _sawmill.Error($"Invalid element on ternary \"{statementElementId}\"");
                                    }
                                }
                            } else if (winSet.FalseStatements is not null){
                                foreach(DMFWinSet statement in winSet.FalseStatements) {
                                    string statementElementId = statement.Element ?? elementId;
                                    InterfaceElement? statementElement = FindElementWithId(statementElementId);
                                    if (_browsePopups.TryGetValue(statementElementId, out var statementPopup)) {
                                        statementPopup.SetProperty(statement.Attribute, HandleEmbeddedWinget(statementElementId, statement.Value, out _));
                                    } else if(statementElement is not null) {
                                        statementElement.SetProperty(statement.Attribute, HandleEmbeddedWinget(statementElementId, statement.Value, out _), manualWinset: true);
                                    } else {
                                        _sawmill.Error($"Invalid element on ternary \"{statementElementId}\"");
                                    }
                                }
                            }
                    } else {
                        InterfaceElement? element = FindElementWithId(elementId);

                        if (_browsePopups.TryGetValue(elementId, out var popup)) {
                            popup.SetProperty(winSet.Attribute, HandleEmbeddedWinget(elementId, winSet.Value, out _));
                        } else if (element != null) {
                            element.SetProperty(winSet.Attribute, HandleEmbeddedWinget(elementId, winSet.Value, out _), manualWinset: true);
                        } else {
                            WarnNoElement(elementId);
                        }
                    }
                }
            }
        } else {
            InterfaceElement? element = FindElementWithId(controlId);
            var attributes = parser.AttributesValues();

            if (CheckParserErrors())
                return;

            if (attributes.TryGetValue("parent", out var parentId) && (string.IsNullOrEmpty(parentId) || parentId.Equals("none", StringComparison.OrdinalIgnoreCase))) {
                // BYOND uses parent="" to detach/remove an element. If the element was already
                // gone, there is nothing left to do.
                if (element == null)
                    return;

                RemoveElement(element);
            } else if (element == null && attributes.TryGetValue("parent", out parentId)) {
                var parent = FindElementWithId(parentId);
                if (parent == null) {
                    _sawmill.Error($"Attempted to create an element with nonexistent parent \"{parentId}\" ({winsetParams})");
                    return;
                }

                attributes["id"] = controlId;
                var childDescriptor = parent.ElementDescriptor.CreateChildDescriptor(_serializationManager, attributes);
                if (childDescriptor == null)
                    return;

                parent.AddChild(childDescriptor);
            } else if (element != null) {
                foreach (var attribute in attributes) {
                    if (_browsePopups.TryGetValue(controlId, out var popup))
                        popup.SetProperty(attribute.Key, attribute.Value);
                    else
                        element.SetProperty(attribute.Key, attribute.Value, manualWinset: true);
                }
            } else {
                WarnNoElement(controlId);
            }
        }
    }

    private readonly HashSet<string> _warnedNoElement = new();

    /// <summary>
    /// A winset on an element the skin does not have. BYOND ignores it; games do it often (Bubberstation sets
    /// /tg/'s "info" and "chat", which its skin renamed). One line for each id (LOG-4).
    /// </summary>
    private void WarnNoElement(string? id) {
        if (_warnedNoElement.Add(id ?? string.Empty))
            _sawmill.Warning($"Invalid element \"{id}\" (winset ignored; more for this id not logged)");
    }

    private bool RemoveElement(InterfaceElement element) {
        if (element is InterfaceMenu.MenuElement menuElement) {
            menuElement.Menu.RemoveElement(menuElement);
            return true;
        }

        if (element is not InterfaceControl control)
            return false;

        foreach (var window in Windows.Values) {
            if (window.RemoveChild(control))
                return true;
        }

        return false;
    }

    /// <summary>A value in a winget() result with more than one value: as url_encode(), with "+" for a space</summary>
    private static string ParamsEncode(string value) {
        var builder = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value)) {
            if (b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9') or (byte)'-' or (byte)'_' or (byte)'.')
                builder.Append((char)b);
            else if (b == (byte)' ')
                builder.Append('+');
            else
                builder.Append('%').Append(b.ToString("x2"));
        }

        return builder.ToString();
    }

    public string WinGet(string controlId, string queryValue, bool forceJson = false, bool forceSnowflake = false) {
        // Property names ignore case. "size.x" and "pos.y" are one number of the value.
        bool TryGetPropertyPath(InterfaceElement element, string name, out IDMFProperty property) {
            name = name.Trim().ToLowerInvariant();
            if (element.TryGetProperty(name, out property!))
                return true;

            if (name.Length > 2 && name[^2] == '.' && name[^1] is 'x' or 'y' && element.TryGetProperty(name[..^2], out var whole)) {
                Vector2i? vector = whole switch {
                    DMFPropertySize size => size.Vector,
                    DMFPropertyPos pos => pos.Vector,
                    DMFPropertyVec2 vec => vec.Vector,
                    _ => null
                };

                if (vector != null) {
                    property = new DMFPropertyNum(name[^1] == 'x' ? vector.Value.X : vector.Value.Y);
                    return true;
                }
            }

            return false;
        }

        bool ParseAndTryGet(InterfaceElement element, string query, out string result) {
            //parse "as blah" from query if it's there
            string[] querySplit = query.Split(" as ");
            IDMFProperty propResult;
            if(querySplit.Length != 2) //must be "thing as blah" or "thing". Anything else is invalid.
                if(TryGetPropertyPath(element, query, out propResult!)){
                    result = forceJson ? propResult.AsJson() : forceSnowflake ? propResult.AsSnowflake() : propResult.AsRaw();
                    return true;
                } else {
                    result = "";
                    return false;
                }
            else{
                if(!TryGetPropertyPath(element, querySplit[0], out propResult!)) {
                    result = "";
                    return false;
                }

                if (forceJson) {
                    result = propResult.AsJson();
                    return true;
                } else if (forceSnowflake) {
                    result = propResult.AsSnowflake();
                    return true;
                }

                switch(querySplit[1]){
                    case "arg":
                        result = propResult.AsArg();
                        break;
                    case "escaped":
                        result = propResult.AsEscaped();
                        break;
                    case "string":
                        result = propResult.AsString();
                        break;
                    case "params":
                        result = propResult.AsParams();
                        break;
                    case "json":
                        result = propResult.AsJson();
                        break;
                    case "json-dm":
                        result = propResult.AsJsonDM();
                        break;
                    case "raw":
                        result = propResult.AsRaw();
                        break;
                    default: // An unknown format is "arg"
                        result = propResult.AsArg();
                        break;
                }

                return true;
            }
        }

        string GetProperty(string elementId, string query) {
            if (_browsePopups.TryGetValue(elementId, out var popup)) {
                string FormatPopupProperty(IDMFProperty? property) {
                    if (property == null)
                        return string.Empty;

                    // forceJson must be honoured here like everywhere else in WinGet.
                    // TGUI windows are browse popups, and TGUI boots with winget(id, "pos")
                    // expecting JSON - returning AsRaw() here handed "400,120" to a caller
                    // that splices the result into a JS object literal, which is a syntax
                    // error the page can only see as a masked "Script error." at :0.
                    if (forceJson)
                        return property.AsJson();

                    return forceSnowflake ? property.AsSnowflake() : property.AsRaw();
                }

                var popupMultiQuery = query.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (popupMultiQuery.Length > 1) {
                    var result = "";
                    foreach (var oneQuery in popupMultiQuery) {
                        if (!popup.TryGetProperty(oneQuery, out var queryResult))
                            _sawmill.Error($"Could not winget property {oneQuery} on browse popup {elementId}");

                        result += oneQuery + "=" + (forceJson ? FormatPopupProperty(queryResult) : ParamsEncode(FormatPopupProperty(queryResult))) + ";";
                    }

                    return result.TrimEnd(';');
                }

                if (popup.TryGetProperty(query, out var value))
                    return FormatPopupProperty(value);

                _sawmill.Error($"Could not winget property {query} on browse popup {elementId}");
                return string.Empty;
            }

            var element = FindElementWithId(elementId);
            if (element == null) {
                _sawmill.Error($"Could not winget element {elementId} because it does not exist");
                return string.Empty;
            }

            var multiQuery = query.Split([';', '&'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if(multiQuery.Length > 1) {
                var result = "";
                foreach(var oneQuery in multiQuery) {
                    if (!ParseAndTryGet(element, oneQuery, out var queryResult))
                        _sawmill.Error($"Could not winget property {oneQuery} on {element.Id}");
                    result += oneQuery + "=" + (forceJson ? queryResult : ParamsEncode(queryResult)) + ";";
                }

                return result.TrimEnd(';');
            } else if (ParseAndTryGet(element, query, out var value))
                return value;

            _sawmill.Error($"Could not winget property {query} on {element.Id}");
            return string.Empty;
        }

        string GetAllProperties(string elementId, bool includeElementPrefix, bool jsonValuesAsRawStrings = false) {
            var element = FindElementWithId(elementId);
            if (element == null) {
                _sawmill.Error($"Could not winget element {elementId} because it does not exist");
                return forceJson ? "{}" : string.Empty;
            }

            if (forceJson) {
                var properties = element
                    .EnumerateProperties()
                    .Select(pair => (includeElementPrefix ? $"{elementId}.{pair.Name}" : pair.Name, pair.Value));

                return BrowserBridgeJson.EncodePropertyMap(properties, jsonValuesAsRawStrings);
            }

            var result = new StringBuilder();
            foreach (var (name, value) in element.EnumerateProperties()) {
                if (result.Length > 0)
                    result.Append(';');

                result.Append(includeElementPrefix ? $"{elementId}.{name}" : name);
                result.Append('=');
                result.Append(forceSnowflake ? value.AsSnowflake() : value.AsRaw());
            }

            return result.ToString();
        }

        IEnumerable<string> ExpandElementId(string elementId) {
            if (!elementId.EndsWith(".*", StringComparison.Ordinal))
                return [elementId];

            var parentId = elementId[..^2];
            // "window.*" is the window and its controls
            if (Windows.TryGetValue(parentId, out var window))
                return window.ChildControls.Select(control => $"{parentId}.{control.Id.Value}").Prepend(parentId);

            if (Menus.TryGetValue(parentId, out var menu))
                return menu.MenuElementsById.Keys.Select(menuElementId => $"{parentId}.{menuElementId}").Prepend(parentId);

            if (MacroSets.TryGetValue(parentId, out var macroSet))
                return macroSet.Macros.Keys.Select(macroId => $"{parentId}.{macroId}");

            _sawmill.Error($"Could not winget wildcard element {elementId} because {parentId} does not exist");
            return [];
        }

        // Element ids are not trimmed: " lbl" is not "lbl"
        var elementIds = controlId
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(ExpandElementId)
            .ToArray();

        if (queryValue == "*") {
            if (elementIds.Length == 0)
                return forceJson ? "{}" : string.Empty;
            if (elementIds.Length == 1)
                return GetAllProperties(elementIds[0], includeElementPrefix: false, jsonValuesAsRawStrings: forceJson);

            if (forceJson) {
                var json = new StringBuilder();
                json.Append('{');

                foreach (var elementId in elementIds) {
                    var elementJson = GetAllProperties(elementId, includeElementPrefix: true, jsonValuesAsRawStrings: true);
                    if (elementJson.Length <= 2)
                        continue;

                    if (json.Length > 1)
                        json.Append(',');

                    json.Append(elementJson.Substring(1, elementJson.Length - 2));
                }

                json.Append('}');
                return json.ToString();
            }

            var allProperties = new StringBuilder();
            foreach (var elementId in elementIds) {
                var elementResult = GetAllProperties(elementId, includeElementPrefix: true);
                if (string.IsNullOrEmpty(elementResult))
                    continue;

                if (allProperties.Length > 0)
                    allProperties.Append(';');

                allProperties.Append(elementResult);
            }

            return allProperties.ToString();
        }

        if (elementIds.Length == 0) {
            var queryResult = queryValue switch {
                // The server will actually never query this because it can predict the answer to be "true"
                // But also have it here in case a local winget ever wants it
                "hwmode" => "true",
                "windows" => string.Join(';', // A browse() popup is a window, though its window element is a pane
                        Windows.Where(pair => !pair.Value.WindowDescriptor.IsPane.Value || _browsePopups.ContainsKey(pair.Key)).Select(pair => pair.Key)),
                "panes" => string.Join(';',
                        Windows.Where(pair => pair.Value.WindowDescriptor.IsPane.Value).Select(pair => pair.Key)),
                "menus" => string.Join(';', Menus.Keys),
                "macros" => string.Join(';', MacroSets.Keys),
                "url" => _netManager.ServerChannel?.RemoteEndPoint.ToString() ?? string.Empty, // TODO: Port should be 0 "if connected to a local .dmb file"
                // The scale pages get as devicePixelRatio: the UI scale (display scale, or the display.uiScale cvar)
                "dpi" => _uiManager.RootControl.UIScale.ToString(CultureInfo.InvariantCulture),
                _ => null
            };

            if (queryResult is null) {
                _sawmill.Error($"Special winget \"{queryValue}\" is not implemented");
                return string.Empty;
            } else {
                return forceJson ? $"\"{HttpUtility.JavaScriptStringEncode(queryResult)}\"" : queryResult;
            }
        } else if (elementIds.Length == 1 && !controlId.Contains(".*", StringComparison.Ordinal)) {
            // A wildcard keeps "element.property" keys even when it finds one element
            return GetProperty(elementIds[0], queryValue);
        }

        // Each element and property is "element.property=value", with the values encoded as in list2params()
        // An element that does not exist, or a property the element does not have, is left out
        var queries = queryValue.Split([';', '&'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new StringBuilder();
        foreach (var elementId in elementIds) {
            var element = FindElementWithId(elementId);
            if (element == null && !_browsePopups.ContainsKey(elementId))
                continue;

            foreach (var query in queries) {
                if (element != null && !TryGetPropertyPath(element, query.Split(" as ")[0], out _))
                    continue;

                if (result.Length > 0)
                    result.Append(';');

                result.Append(elementId).Append('.').Append(query).Append('=');
                result.Append(forceJson ? GetProperty(elementId, query) : ParamsEncode(GetProperty(elementId, query)));
            }
        }

        return result.ToString();
    }

    public void Output(string? control, string value) {
        InterfaceControl? interfaceElement;
        string? data = null;

        if (control != null) {
            string[] split = control.Split(":");

            // ":browser:function" is the default control of a type, then the function
            if (control.StartsWith(':') && split.Length > 1)
                split = [":" + split[1], .. split[2..]];

            interfaceElement = FindElementWithId(split[0]) as InterfaceControl;
            if (interfaceElement == null &&
                split[0].EndsWith(".browser", StringComparison.Ordinal)) {
                string browserControlId = split[0][..^".browser".Length];
                if (FindElementWithId(browserControlId) is ControlBrowser browser) {
                    interfaceElement = browser;
                }
            }

            if (split.Length > 1) data = split[1];
        } else {
            interfaceElement = DefaultOutput;
        }

        if (interfaceElement == null) {
            // Silently dropping these hides real failures: TGUI delivers its entire payload
            // through output() to "<id>.browser:update", so one unresolved id leaves the
            // interface with no data at all.
            _sawmill.Error($"Could not output to \"{control}\" because no such element exists");
            return;
        }

        interfaceElement.Output(value, data);
    }

    public void WinClone(string controlId, string cloneId) {
        ElementDescriptor? elementDescriptor = InterfaceDescriptor.GetElementDescriptor(controlId);

        elementDescriptor = elementDescriptor?.CreateCopy(_serializationManager, cloneId);

        // If window_name is "window", "pane", "menu", or "macro", and the skin file does not have a control of
        // that name already, we will create a new control of that type from scratch.
        if (elementDescriptor == null) {
            switch (controlId) {
                case "window":
                    elementDescriptor = new WindowDescriptor(cloneId);
                    break;
                case "menu":
                    elementDescriptor = new MenuDescriptor(cloneId);
                    break;
                case "macro":
                    elementDescriptor = new MacroSetDescriptor(cloneId);
                    break;
                default:
                    _sawmill.Error($"Invalid element to winclone \"{controlId}\"");
                    return;
            }
        }

        if (elementDescriptor is WindowDescriptor windowDescriptor) {
            // Cloned windows start off non-visible
            elementDescriptor = windowDescriptor.WithVisible(_serializationManager, false);
        }

        LoadDescriptor(elementDescriptor);
        if (elementDescriptor is WindowDescriptor && Windows.TryGetValue(cloneId, out var window)) {
            window.CreateChildControls();
        }
    }

    private void Reset() {
        _uiManager.MainViewport.Visible = false;
        //close windows if they're open, and clear all child ui elements
        foreach (var window in Windows.Values){
            window.CloseChildWindow();
            window.UIElement.RemoveAllChildren();
            // The main window's element sits in the state root; left there, a reconnect stacked a second one
            window.UIElement.Orphan();
        }

        // browse() popups go with their server (BYOND). Left open, they stayed on top of the next server's map.
        foreach (var popup in _browsePopups.Values.ToArray())
            popup.Close();
        _browsePopups.Clear();
        _pendingBrowseWindows.Clear();
        _knownBrowseWindows.Clear();
        // input() and alert() of the old server: no one waits for the answer (MISC-16)
        PromptWindow.CloseAll();
        _uploads.Reset();

        // titlebar=false was set by the old skin
        _clyde.MainWindow.SetStyles(OSWindowStyles.None);
        Windows.Clear();
        Menus.Clear();
        OpenDreamMenu.SkinGone();
        foreach (var macroSet in MacroSets.Values)
            macroSet.Shutdown();
        MacroSets.Clear();
        // The main window keeps its id over a reconnect; left in, the next skin's load threw and the map never drew
        ClydeWindowIdToControl.Clear();

        _inputManager.ResetAllBindings();
        SetupBaseDreamBinds();
    }

    private void LoadInterface(InterfaceDescriptor descriptor) {
        InterfaceDescriptor = descriptor;

        foreach (MacroSetDescriptor macroSet in descriptor.MacroSetDescriptors) {
            LoadDescriptor(macroSet);
        }

        foreach (MenuDescriptor menuDescriptor in InterfaceDescriptor.MenuDescriptors) {
            LoadDescriptor(menuDescriptor);
        }

        foreach (WindowDescriptor windowDescriptor in InterfaceDescriptor.WindowDescriptors) {
            LoadDescriptor(windowDescriptor);
        }

        foreach (ControlWindow window in Windows.Values) {
            window.CreateChildControls();

            foreach (InterfaceControl control in window.ChildControls) {
                if (control.IsDefault) {
                    switch (control) {
                        case ControlOutput controlOutput: DefaultOutput = controlOutput; break;
                        case ControlInfo controlInfo: DefaultInfo = controlInfo; break;
                        case ControlMap controlMap: DefaultMap = controlMap; break;
                    }
                }
            }
        }

        if (DefaultWindow == null)
            throw new Exception("Given DMF did not have a default window");

        DefaultWindow.RegisterOnClydeWindow(_clyde.MainWindow);
        DefaultWindow.UIElement.Name = "MainWindow";
        LayoutContainer.SetAnchorRight(DefaultWindow.UIElement, 1);
        LayoutContainer.SetAnchorBottom(DefaultWindow.UIElement, 1);

        _uiManager.StateRoot.AddChild(DefaultWindow.UIElement);

        if (DefaultWindow.GetClydeWindow() is { } clydeWindow) {
            ClydeWindowIdToControl.Add(clydeWindow.Id, DefaultWindow);
        }

        OpenDreamMenu.Attach();
        ScheduleSkinDump();
    }

    /// <summary>
    /// Writes every skin element's computed properties to the path in
    /// <see cref="OpenDreamCVars.SkinDumpPath"/>, if one is configured.
    ///
    /// This is the client-side half of the skin parity harness: it produces the same
    /// information as the "Dump Skin State" verb without needing anyone to click anything,
    /// so a headless run can be diffed against a DreamSeeker capture.
    /// </summary>
    private void ScheduleSkinDump() {
        var dumpPath = _cfg.GetCVar(OpenDreamCVars.SkinDumpPath);
        if (string.IsNullOrWhiteSpace(dumpPath))
            return;

        var delay = _cfg.GetCVar(OpenDreamCVars.SkinDumpDelay);

        // Delayed so anchoring and splitter layout have settled by the time we read them.
        Timer.Spawn(TimeSpan.FromSeconds(delay), () => {
            try {
                WriteSkinDump(dumpPath);
                _sawmill.Info($"Skin dump written to {dumpPath}");
            } catch (Exception e) {
                _sawmill.Error($"Failed to write skin dump to {dumpPath}: {e}");
            }
        });
    }

    /// <remarks>
    /// Content assemblies are sandboxed and cannot touch System.IO, so the dump goes through
    /// Robust's UserData. The path is relative to the client's user data directory.
    /// </remarks>
    private void WriteSkinDump(string dumpPath) {
        var json = new StringBuilder();
        json.Append("{\"engine\":\"opendream\",\"reference_window_size\":");

        var mainWindowSize = WinGet("mainwindow", "size", forceJson: true);
        json.Append(string.IsNullOrEmpty(mainWindowSize) ? "\"\"" : mainWindowSize);

        json.Append(",\"containers\":[");
        var containerIds = Windows.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        for (var i = 0; i < containerIds.Length; i++) {
            if (i > 0)
                json.Append(',');
            json.Append('"').Append(HttpUtility.JavaScriptStringEncode(containerIds[i])).Append('"');
        }

        json.Append("],\"elements\":{");

        var first = true;
        foreach (var containerId in containerIds) {
            // The window/pane itself, then each of its child controls.
            AppendElement(json, containerId, containerId, ref first);

            foreach (var control in Windows[containerId].ChildControls) {
                var childId = control.Id.Value;
                AppendElement(json, $"{containerId}.{childId}", childId, ref first);
            }
        }

        json.Append("}}");

        var path = new ResPath(dumpPath).ToRootedPath();
        _resourceManager.UserData.CreateDir(path.Directory);

        using var writer = _resourceManager.UserData.OpenWriteText(path);
        writer.Write(json.ToString());
    }

    private void AppendElement(StringBuilder json, string queryId, string outputId, ref bool first) {
        var properties = WinGet(queryId, "*", forceJson: true);
        if (string.IsNullOrEmpty(properties) || properties == "{}")
            return;

        if (!first)
            json.Append(',');
        first = false;

        json.Append('"').Append(HttpUtility.JavaScriptStringEncode(outputId)).Append("\":");
        json.Append(properties);
    }

    private void OnWindowFocused(WindowFocusedEventArgs args) {
        if (!args.Focused && args.Window == _clyde.MainWindow)
            InterfaceMacro.ReleaseAnyPresses(_inputManager);

        if (ClydeWindowIdToControl.TryGetValue(args.Window.Id, out var controlWindow)) {
            _sawmill.Verbose($"window id {controlWindow.Id} was {(args.Focused ? "focused" : "defocused")}");
            WindowDescriptor descriptor = (WindowDescriptor)controlWindow.ElementDescriptor;
            descriptor.Focus = new DMFPropertyBool(args.Focused);
            if (args.Focused && MacroSets.TryGetValue(descriptor.Macro.AsRaw(), out var windowMacroSet)) {
                _sawmill.Verbose($"Activating macroset {descriptor.Macro}");
                windowMacroSet.SetActive();
            }
        } else {
            _sawmill.Verbose($"window id was not found (probably a modal) but was {(args.Focused ? "focused" : "defocused")}");
        }
    }

    private void LoadDescriptor(ElementDescriptor descriptor) {
        switch (descriptor) {
            case MacroSetDescriptor macroSetDescriptor:
                InterfaceMacroSet macroSet = new(macroSetDescriptor, _entitySystemManager, _inputManager, _uiManager);

                MacroSets[macroSet.Id.Value] = macroSet;
                break;
            case MenuDescriptor menuDescriptor:
                InterfaceMenu menu = new(menuDescriptor);

                Menus.Add(menu.Id.Value, menu);
                break;
            case WindowDescriptor windowDescriptor:
                ControlWindow window = new ControlWindow(windowDescriptor);

                Windows.Add(windowDescriptor.Id.Value, window);
                if (window.IsDefault) {
                    DefaultWindow = window;
                }

                if (window.GetClydeWindow() is { } clydeWindow) {
                    ClydeWindowIdToControl.Add(clydeWindow.Id, window);
                }

                break;
        }
    }

    private void OnPromptFinished(int promptId, DreamValueType responseType, object? response) {
        var msg = new MsgPromptResponse {
            PromptId = promptId,
            Type = responseType,
            Value = response
        };

        OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
        _netManager.ClientSendMessage(msg);
    }
}

public sealed class CursorHolder(IClyde clyde) {
    public readonly ICursor? BaseCursor;
    public readonly ICursor? DragCursor = OpenDreamClient.Input.ByondCursors.Drag(clyde);
    public readonly ICursor? OverCursor;
    public readonly ICursor? DropCursor = OpenDreamClient.Input.ByondCursors.Drop(clyde);
    public readonly bool AllStateSet;

    /// <summary>Test probe: the hotspot of the base pointer ("all" or "")</summary>
    public readonly Vector2i? BaseHotspot;

    public CursorHolder(IClyde clyde, DMIResource resource) : this(clyde) {
        var allCursor = resource.GetStateAsImage(clyde, "all", out var allHotspot);

        if (allCursor is not null) { //all overrides all possible states
            BaseHotspot = allHotspot;
            BaseCursor = allCursor;
            DragCursor = BaseCursor;
            DropCursor = BaseCursor;
            OverCursor = BaseCursor;
            AllStateSet = true;
        } else {
            BaseCursor = resource.GetStateAsImage(clyde, "", out var baseHotspot);
            if (BaseCursor != null)
                BaseHotspot = baseHotspot;
            OverCursor = resource.GetStateAsImage(clyde, "over");
            DragCursor = resource.GetStateAsImage(clyde, "drag") ?? DragCursor;
            DropCursor = resource.GetStateAsImage(clyde, "drop") ?? DropCursor;
        }
    }
}

public interface IDreamInterfaceManager {
    /// <summary>Leave the server and join it, or the address ("host:port"), again in this client</summary>
    void Reconnect(string? address, bool relaunch);

    /// <summary>The server went away for a world.Reboot(): this client joins it again when it is back</summary>
    bool RebootReconnecting { get; }

    /// <summary>Starts the reconnect when the last disconnect was a reboot; false if it was not</summary>
    bool StartRebootReconnect();

    /// <summary>The player gives up waiting for the rebooted server: the main menu</summary>
    void StopRebootReconnect(bool joinFailed = false);

    Dictionary<string, ControlWindow> Windows { get; }
    Dictionary<string, InterfaceMenu> Menus { get; }
    Dictionary<string, InterfaceMacroSet> MacroSets { get; }
    public ControlWindow? DefaultWindow { get; }
    public ControlOutput? DefaultOutput { get; }
    public ControlInfo? DefaultInfo { get; }
    public ControlMap? DefaultMap { get; }
    public ViewRange View { get; }

    /// <summary>
    /// How far the camera is panned from the eye, in tiles, so the tile-visibility
    /// window can cover the same region the camera shows.
    /// </summary>
    public Vector2 CameraPan { get; }

    /// <summary>client.pixel_x/y in tiles: the view moves by them</summary>
    public Vector2 ClientPixelOffset { get; }

    /// <summary>The part of <see cref="ClientPixelOffset"/> that comes from a running animation, like gun recoil</summary>
    public Vector2 ClientPixelShake { get; }

    /// <summary>
    /// The default map's displayed region in tiles, relative to the view's bottom-left: the view,
    /// grown to include screen objects placed outside it as BYOND does.
    /// </summary>
    public ScreenLocationBounds DefaultMapBounds { get; }

    /// <summary>Called by the renderer with the bounds of the default map's screen objects, view included.</summary>
    void UpdateDefaultMapScreenBounds(ScreenLocationBounds bounds);

    public bool ShowPopupMenus { get; }
    /// <summary>client.mob. The view is attached to client.eye, which can be another atom.</summary>
    public NetEntity Mob { get; }
    public OpenDreamShared.Dream.ColorMatrix ClientColor { get; }
    public int IconSize { get; }
    public MapFormat MapFormat { get; }
    public CursorHolder Cursors { get; }

    void Initialize();
    void FrameUpdate(FrameEventArgs frameEventArgs);
    InterfaceElement? FindElementWithId(string id);
    void SaveScreenshot(bool openDialog);
    void LoadInterfaceFromSource(string source);

    public void OpenAlert(string title, string message, string button1, string? button2, string? button3, Action<DreamValueType, object?>? onClose);
    public void Prompt(DreamValueType types, string title, string message, string defaultValue, Action<DreamValueType, object?>? onClose);
    public void RunCommand(string fullCommand, bool isRepeating = false, NetEntity? atomContext = null, string? atomRefContext = null);

    /// <summary>
    /// A command typed in the command bar, at Enter. False when it did not run (no verb of that name, a wrong
    /// argument): the bar keeps its text then, as in BYOND.
    /// </summary>
    public bool RunTypedCommand(string text);
    public void StopRepeatingCommand(string command);
    public void WinSet(string? controlId, string winsetParams);

    /// <summary>
    /// A winset or command that the server or a page started, not the user (winset() from DM, Byond.winset in a
    /// page, a byond://winset link, animate() commands). Local-only commands such as .bugreport refuse these.
    /// </summary>
    public void WinSetFromServer(string? controlId, string winsetParams);
    public void RunServerCommand(string command, NetEntity? atomContext = null, string? atomRefContext = null);

    public string WinGet(string controlId, string queryValue, bool forceJson = false, bool forceSnowflake = false);
}
