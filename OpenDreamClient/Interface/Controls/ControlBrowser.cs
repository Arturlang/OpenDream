using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using OpenDreamShared;
using OpenDreamShared.Interface.Descriptors;
using OpenDreamShared.Interface.DMF;
using OpenDreamClient.Resources;
using OpenDreamClient.Resources.ResourceTypes;
using OpenDreamShared.Dream;
using OpenDreamShared.Network.Messages;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.WebView;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;
using Robust.Shared.Utility;

namespace OpenDreamClient.Interface.Controls;

internal sealed partial class ControlBrowser : InterfaceControl {
    /// <summary>
    /// Reports uncaught script errors back to the client log.
    ///
    /// CEF's console output is not exposed through IWebViewControl, so a page that dies on a
    /// script error is otherwise completely silent - you only see the browser's own error text.
    /// This routes them through the byond:// interception that is already in place.
    /// </summary>
    private const string BrowserErrorShim = """
        <script>
        (function() {
            if (window.__opendreamErrorShim)
                return;

            window.__opendreamErrorShim = true;

            function report(kind, message, source, line) {
                try {
                    var text = kind + ": " + String(message);
                    if (source)
                        text += " (" + String(source) + (line ? ":" + String(line) : "") + ")";

                    // Fire-and-forget; the client cancels the navigation and logs the query.
                    var img = new Image();
                    img.src = "byond://odlog?text=" + encodeURIComponent(text);
                } catch (e) {
                    // Never let the reporter itself throw.
                }
            }

            window.addEventListener("error", function(event) {
                if (event && event.message)
                    report("script error", event.message, event.filename, event.lineno);
                else if (event && event.target && event.target.src)
                    report("resource error", "failed to load " + event.target.src);
            }, true);

            window.addEventListener("unhandledrejection", function(event) {
                report("unhandled rejection", event && event.reason ? event.reason : "unknown");
            });

            var originalConsoleError = window.console && window.console.error;
            if (originalConsoleError) {
                window.console.error = function() {
                    report("console.error", Array.prototype.join.call(arguments, " "));
                    return originalConsoleError.apply(window.console, arguments);
                };
            }

            // The page's message entrypoint gets assigned later (window.update = ...), and a
            // throw inside it is masked because the caller is an injected URL-less script.
            // Trapping the assignment lets us wrap the real function and report the actual
            // exception - name, message, stack and the offending input - from inside the page.
            (function() {
                var realUpdate;
                var wrappedUpdate = function() {
                    try {
                        return realUpdate.apply(this, arguments);
                    } catch (e) {
                        var input;
                        try { input = String(arguments[0]).slice(0, 400); } catch (e2) { input = "?"; }
                        report("update() threw",
                            String(e && e.name) + ": " + String(e && e.message) +
                            "\n  input: " + input +
                            "\n  stack: " + String(e && e.stack).slice(0, 1200));
                        throw e;
                    }
                };

                try {
                    Object.defineProperty(window, "update", {
                        configurable: true,
                        get: function() { return realUpdate && wrappedUpdate; },
                        set: function(fn) { realUpdate = fn; }
                    });
                } catch (e) {
                }
            })();
        })();
        </script>
        """;

    // Reports page loads, so popups whose page never sets its own visibility can be shown, and later title changes
    private const string BrowserLoadShim = """
        <script>
        (function() {
            if (window.__opendreamLoadShim)
                return;
            window.__opendreamLoadShim = true;
            window.addEventListener("load", function() {
                var title = document.title || "";
                (new Image()).src = "byond://odloaded?title=" + encodeURIComponent(title);
                if (!document.head)
                    return;
                new MutationObserver(function() {
                    if (document.title === title)
                        return;
                    title = document.title;
                    (new Image()).src = "byond://odtitle?title=" + encodeURIComponent(title);
                }).observe(document.head, {childList: true, characterData: true, subtree: true});
            });
        })();
        </script>
        """;

    // UI-42: a page that sizes its own control by a byond://winset navigation and measures itself next (/tg/'s and
    // TGMC's tooltip.html: size=999x999, measure the box, size to the box). BYOND resized the control before the
    // script went on; here the resize comes frames later, so the page measured at the old size: each tooltip came out
    // 2 px wider than the last (its "+ 2" hack), wrapped and tall. Until the real resize, the page is laid out at the
    // size it set (the root element as its box).
    private const string BrowserSelfSizeShimTemplate = """
        <script>
        (function() {
            if (window.__odSelfSize)
                return;
            var ids = __OPENDREAM_SELF_IDS__;
            var want = null, saved = null;
            function clear() {
                if (want === null)
                    return;
                document.documentElement.style.cssText = saved;
                want = null;
            }
            window.addEventListener("resize", function() {
                if (want === null)
                    return;
                if (Math.abs(window.innerWidth - want[0]) <= 1 && Math.abs(window.innerHeight - want[1]) <= 1)
                    clear();
            });
            window.__odSelfSize = function(url) {
                var m = /^byond:\/\/winset\?(.*)$/i.exec(url);
                if (!m)
                    return;
                var id = null, size = null;
                var parts = m[1].split(/[;&]/);
                for (var i = 0; i < parts.length; i++) {
                    var kv = parts[i].split("=");
                    var key = decodeURIComponent(kv[0] || "");
                    var value = decodeURIComponent(kv.slice(1).join("="));
                    if (key === "id")
                        id = value;
                    else if (key === "size")
                        size = value;
                }
                if (id === null || size === null || ids.indexOf(id) < 0)
                    return;
                var wh = /^(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)$/.exec(size);
                if (!wh)
                    return;
                var dpr = window.devicePixelRatio || 1;
                var w = parseFloat(wh[1]) / dpr, h = parseFloat(wh[2]) / dpr;
                if (Math.abs(window.innerWidth - w) < 1 && Math.abs(window.innerHeight - h) < 1) {
                    clear();
                    return;
                }
                var root = document.documentElement;
                if (want === null)
                    saved = root.style.cssText;
                want = [w, h];
                root.style.cssText = saved + ";position:relative;width:" + w + "px;height:" + h + "px";
            };
        })();
        </script>
        """;

    // BYOND 516's window.BYOND API. Requests go as image loads: unlike navigations, they do not cancel each other.
    private const string BrowserByondApiShim = """
        <script>
        (function() {
            if (window.__opendreamByondApi)
                return;
            window.__opendreamByondApi = true;

            // A byond:// navigation goes as an image load, as BYOND takes it: the page stays as it is. Two
            // navigations in one script task cancel the first in Chromium: tgchat's relaunch does
            // location.href = "byond://" + url, then .quit (a navigation too), and BYOND does both. A navigation
            // while the page loads stops the load, also when it is cancelled: TGUI's Byond.call does
            // location.href = "byond://..." and a page that did it before its first paint stayed white.
            var navCount = 0;
            // A relative "?..." link of the page (VV, admin panels, datum/browser UIs) is a topic in BYOND. As a
            // navigation it went to the browser, which took it as a topic only when it matched the page's address
            // at that moment: two in one task, or one at a bad moment, reloaded the page instead.
            function isTopicLink(url) {
                var u = new URL(url);
                return u.origin == location.origin && u.search.length > 1 &&
                    (u.pathname == location.pathname || u.pathname == "/" || /\.html?$/i.test(u.pathname));
            }
            if (window.navigation && window.navigation.addEventListener) {
                window.navigation.addEventListener("navigate", function(e) {
                    var url = e.destination && e.destination.url;
                    if (!e.cancelable || !url || !(/^byond:/i.test(url) || isTopicLink(url)))
                        return;
                    e.preventDefault();
                    if (window.__odSelfSize)
                        window.__odSelfSize(url);
                    // A new address each time: an image of an address loaded before comes from the cache, no request
                    (new Image()).src = "byond://odnav?n=" + (++navCount) + "_" + Date.now() + "&url=" + encodeURIComponent(url);
                });
            }

            // BYOND's Chromium pages before window.BYOND: tgui of BeeStation / NSV13 counts a page as in BYOND only
            // when it has cef_to_byond (or IE's Trident), and sends its messages with cef_to_byond("byond://?...")
            if (!window.cef_to_byond) {
                window.cef_to_byond = function(url) {
                    (new Image()).src = "byond://odnav?n=" + (++navCount) + "_" + Date.now() + "&url=" + encodeURIComponent(String(url));
                };
            }

            if (window.BYOND)
                return;

            var next = 0;
            function hyphen(key) {
                return String(key).replace(/[A-Z]/g, function(c) { return "-" + c.toLowerCase(); });
            }
            function send(url) {
                (new Image()).src = url;
            }
            function enc(value) {
                return encodeURIComponent(value === null || value === undefined ? "" : String(value));
            }

            window.BYOND = {
                winget: function(id, props) {
                    var list = Array.isArray(props) ? props : [props === undefined || props === null ? "*" : props];
                    var property = list.map(hyphen).join(",");
                    return new Promise(function(resolve) {
                        var callback = "__opendreamWinget" + (++next);
                        window[callback] = function(value) {
                            delete window[callback];
                            resolve(value);
                        };
                        send("byond://odwinget?id=" + enc(id) + "&property=" + enc(property) + "&callback=" + callback);
                    });
                },
                winset: function(id, props) {
                    if (id === null || id === undefined || id === "")
                        return; // BYOND does nothing without an id
                    var parts = ["id=" + enc(id)];
                    for (var key in props) {
                        if (Object.prototype.hasOwnProperty.call(props, key))
                            parts.push(enc(hyphen(key)) + "=" + enc(props[key]));
                    }
                    send("byond://odwinset?" + parts.join("&"));
                },
                command: function(command) {
                    send("byond://odwinset?command=" + enc(command));
                },
                topic: function(params) {
                    var parts = [];
                    for (var key in params) {
                        if (Object.prototype.hasOwnProperty.call(params, key))
                            parts.push(enc(key) + "=" + enc(params[key]));
                    }
                    send("byond://odtopic?" + parts.join("&"));
                }
            };
        })();
        </script>
        """;

    // On a Russian layout keydown reports "ц" for W but macros use "W". This makes keydown report the macro's name.
    private const string BrowserKeyShim = """
        <script>
        (function() {
            if (window.__opendreamKeyShim)
                return;
            window.__opendreamKeyShim = true;

            var realKey = Object.getOwnPropertyDescriptor(KeyboardEvent.prototype, "key").get;
            var marks = {186: ";:", 187: "=+", 188: ",<", 189: "-_", 190: ".>", 191: "/?", 192: "`~",
                219: "[{", 220: "\\|", 221: "]}", 222: "'\""};
            Object.defineProperty(KeyboardEvent.prototype, "key", {
                configurable: true,
                enumerable: true,
                get: function() {
                    var key = realKey.call(this);
                    if (this.type === "keypress" || key.length !== 1 || !/\p{L}/u.test(key) || /\p{Script=Latin}/u.test(key))
                        return key;
                    var code = this.keyCode;
                    if (code >= 65 && code <= 90) {
                        var letter = String.fromCharCode(code);
                        return key === key.toLowerCase() ? letter.toLowerCase() : letter;
                    }
                    return marks[code] ? marks[code].charAt(this.shiftKey ? 1 : 0) : key;
                }
            });
        })();
        </script>
        """;

    private const string BrowserStorageShim = """
        <script>
        (function() {
            if (window.__opendreamStorageShim)
                return;

            window.__opendreamStorageShim = true;

            function key(name) {
                return "opendream:byondstorage:" + String(name);
            }

            function notifyUpdated() {
                if (typeof Event === "function") {
                    document.dispatchEvent(new Event("byondstorageupdated"));
                    return;
                }

                var event = document.createEvent("Event");
                event.initEvent("byondstorageupdated", false, false);
                document.dispatchEvent(event);
            }

            window.hubStorage = {
                getItem: function(name) {
                    try {
                        return Promise.resolve(window.localStorage.getItem(key(name)));
                    } catch (err) {
                        return Promise.resolve(null);
                    }
                },
                setItem: function(name, value) {
                    try {
                        window.localStorage.setItem(key(name), String(value));
                    } finally {
                        notifyUpdated();
                    }

                    return Promise.resolve();
                },
                removeItem: function(name) {
                    try {
                        window.localStorage.removeItem(key(name));
                    } finally {
                        notifyUpdated();
                    }

                    return Promise.resolve();
                },
                clear: function() {
                    try {
                        var prefix = key("");
                        for (var i = window.localStorage.length - 1; i >= 0; i--) {
                            var storageKey = window.localStorage.key(i);
                            if (storageKey && storageKey.indexOf(prefix) === 0)
                                window.localStorage.removeItem(storageKey);
                        }
                    } finally {
                        notifyUpdated();
                    }

                    return Promise.resolve();
                }
            };

            notifyUpdated();
        })();
        </script>
        """;

    private const string BrowserGeometryShimTemplate = """
        <script>
        (function() {
            if (window.__opendreamGeometryShim)
                return;

            var geometry = { x: __OPENDREAM_GEOMETRY_X__, y: __OPENDREAM_GEOMETRY_Y__ };
            var screenDims = { w: __OPENDREAM_SCREEN_W__, h: __OPENDREAM_SCREEN_H__ };

            window.__opendreamGeometryShim = {
                set: function(x, y, w, h) {
                    geometry.x = Number(x) || 0;
                    geometry.y = Number(y) || 0;
                    if (Number(w) > 0)
                        screenDims.w = Number(w);
                    if (Number(h) > 0)
                        screenDims.h = Number(h);
                }
            };

            function defineWindowNumber(name, getter) {
                try {
                    Object.defineProperty(window, name, {
                        configurable: true,
                        get: getter
                    });
                } catch (err) {
                }
            }

            // The geometry is in display pixels; the page gives CSS pixels. TGUI multiplies by devicePixelRatio
            // (the UI scale) to get display pixels again.
            function css(v) { return v / (window.devicePixelRatio || 1); }

            defineWindowNumber("screenLeft", function() { return css(geometry.x); });
            defineWindowNumber("screenTop", function() { return css(geometry.y); });
            defineWindowNumber("screenX", function() { return css(geometry.x); });
            defineWindowNumber("screenY", function() { return css(geometry.y); });

            try {
                Object.defineProperty(MouseEvent.prototype, "screenX", {
                    configurable: true,
                    get: function() { return css(geometry.x) + this.clientX; }
                });
                Object.defineProperty(MouseEvent.prototype, "screenY", {
                    configurable: true,
                    get: function() { return css(geometry.y) + this.clientY; }
                });
            } catch (err) {
            }

            // Under offscreen rendering, CEF reports the embedded control's dimensions as
            // the screen. TGUI clamps every window to screen.availWidth/Height, so a tiny
            // or zero "screen" shrinks each window it opens down to nothing.
            function defineScreenNumber(name, getter) {
                try {
                    Object.defineProperty(window.screen, name, {
                        configurable: true,
                        get: getter
                    });
                } catch (err) {
                }
            }

            defineScreenNumber("width", function() { return css(screenDims.w); });
            defineScreenNumber("height", function() { return css(screenDims.h); });
            defineScreenNumber("availWidth", function() { return css(screenDims.w); });
            defineScreenNumber("availHeight", function() { return css(screenDims.h); });
            defineScreenNumber("availLeft", function() { return 0; });
            defineScreenNumber("availTop", function() { return 0; });

            // Hand titlebar drags to the client instead of letting TGUI drag itself.
            // TGUI's JS drag derives positions from MouseEvent.screenX, which we fake as
            // injected-geometry + clientX - and the injection races the mouse events that
            // follow each window move, so the window oscillates while dragged. The client
            // moving the panel from real mouse input has no feedback loop at all.
            //
            // The client cannot see the button release itself (clicks consumed by UI
            // controls never reach the input manager's key state), so the page reports it.
            // During a native drag the window follows the cursor, keeping the cursor over
            // this page, so mouseup arrives here reliably.
            var odNativeDragging = false;

            function odDragBeacon(what) {
                (new Image()).src = "byond://oddrag?e=" + what;
            }

            function odEndNativeDrag() {
                if (!odNativeDragging)
                    return;

                odNativeDragging = false;
                odDragBeacon("end");
            }

            // After a native drag, TGUI stores the window's place (it opens there next time) as at the end of its
            // own drag: a press and release on its title bar at one point. The client calls this after the last
            // geometry, so the place TGUI computes is the window's own.
            var odReplaying = false;
            window.__odStoreGeometry = function() {
                var zone = document.querySelector(".TitleBar__dragZone");
                if (!zone)
                    return;
                odReplaying = true;
                try {
                    var at = { bubbles: true, cancelable: true, button: 0, clientX: 4, clientY: 4 };
                    zone.dispatchEvent(new MouseEvent("mousedown", at));
                    document.dispatchEvent(new MouseEvent("mouseup", at));
                } finally {
                    odReplaying = false;
                }
            };

            window.addEventListener("mousedown", function(ev) {
                if (odReplaying || !ev.target || !ev.target.closest)
                    return;

                // A stray mousedown while we think a drag is active means the release was
                // missed (e.g. it happened outside the game window) - recover first.
                odEndNativeDrag();

                var dragZone = ev.target.closest(".TitleBar__dragZone");
                var altDrag = ev.altKey && ev.target.closest(".Window__rest");
                if (!dragZone && !altDrag)
                    return;

                // Swallow every button here: TGUI's own drag handler doesn't filter by
                // button, and its screenX-based drag is the stuttery thing being replaced.
                ev.stopImmediatePropagation();
                ev.preventDefault();

                if (ev.button === 0) {
                    odNativeDragging = true;
                    odDragBeacon("start");
                }
            }, true);

            window.addEventListener("mouseup", function(ev) {
                if (ev.button === 0)
                    odEndNativeDrag();
            }, true);

            window.addEventListener("blur", odEndNativeDrag);

            var nativeControls = {};
            var nativeControlFrame;
            var originalWinset;
            var originalGetBoundingClientRect = Element.prototype.getBoundingClientRect;
            var lastMeasuredElement;
            var lastMeasuredElementTime = 0;
            var nativeControlMaintenanceTimer;
            window.__opendreamNativeControls = nativeControls;

            Element.prototype.getBoundingClientRect = function() {
                var rect = originalGetBoundingClientRect.apply(this, arguments);
                lastMeasuredElement = this;
                lastMeasuredElementTime = performance.now();
                return rect;
            };

            function parsePair(value, separator) {
                if (typeof value !== "string")
                    return null;

                var parts = value.split(separator);
                if (parts.length !== 2)
                    return null;

                return {
                    x: Number(parts[0]) || 0,
                    y: Number(parts[1]) || 0
                };
            }

            function updateOwnGeometry(id, params) {
                if (id !== Byond.windowId || !params || typeof params !== "object" || !params.pos)
                    return;

                var position = parsePair(params.pos, ",");
                if (!position)
                    return;

                window.__opendreamGeometryShim.set(position.x, position.y);
            }

            function copyParams(params) {
                var copy = {};
                for (var key in params) {
                    if (Object.prototype.hasOwnProperty.call(params, key))
                        copy[key] = params[key];
                }

                return copy;
            }

            function makeParamsKey(params) {
                return [
                    params.parent || "",
                    params.id || "",
                    params.type || "",
                    params.pos || "",
                    params.size || "",
                    params["opendream-clip-offset"] || "",
                    params["opendream-full-size"] || ""
                ].join("|");
            }

            function sendNativeControlWinset(id, params, entry) {
                if (entry) {
                    var key = makeParamsKey(params);
                    if (entry.lastSentKey === key)
                        return;

                    entry.lastSentKey = key;
                }

                originalWinset.call(Byond, id, params);
            }

            function observeNativeControlElement(entry, element) {
                if (entry.element === element)
                    return;

                if (entry.resizeObserver) {
                    entry.resizeObserver.disconnect();
                    entry.resizeObserver = null;
                }

                entry.element = element;
                if (window.ResizeObserver) {
                    entry.resizeObserver = new ResizeObserver(scheduleNativeControlUpdate);
                    entry.resizeObserver.observe(element);
                }
            }

            function hasNativeControls() {
                for (var id in nativeControls) {
                    if (Object.prototype.hasOwnProperty.call(nativeControls, id))
                        return true;
                }

                return false;
            }

            function ensureNativeControlMaintenance() {
                if (nativeControlMaintenanceTimer)
                    return;

                nativeControlMaintenanceTimer = setInterval(function() {
                    if (!hasNativeControls()) {
                        clearInterval(nativeControlMaintenanceTimer);
                        nativeControlMaintenanceTimer = null;
                        return;
                    }

                    scheduleNativeControlUpdate();
                }, 125);
            }

            function intersectRects(a, b) {
                var left = Math.max(a.left, b.left);
                var top = Math.max(a.top, b.top);
                var right = Math.min(a.right, b.right);
                var bottom = Math.min(a.bottom, b.bottom);

                return {
                    left: left,
                    top: top,
                    right: right,
                    bottom: bottom,
                    width: Math.max(0, right - left),
                    height: Math.max(0, bottom - top)
                };
            }

            function getVisibleRect(element, rect) {
                var visible = {
                    left: rect.left,
                    top: rect.top,
                    right: rect.right,
                    bottom: rect.bottom,
                    width: rect.right - rect.left,
                    height: rect.bottom - rect.top
                };

                for (var parent = element.parentElement; parent; parent = parent.parentElement) {
                    var style = window.getComputedStyle(parent);
                    var overflow = style.overflow + style.overflowX + style.overflowY;
                    if (overflow.indexOf("hidden") !== -1 ||
                            overflow.indexOf("auto") !== -1 ||
                            overflow.indexOf("scroll") !== -1 ||
                            overflow.indexOf("overlay") !== -1 ||
                            overflow.indexOf("clip") !== -1) {
                        visible = intersectRects(visible, originalGetBoundingClientRect.call(parent));
                    }
                }

                visible = intersectRects(visible, {
                    left: 0,
                    top: 0,
                    right: window.innerWidth,
                    bottom: window.innerHeight
                });

                return visible;
            }

            function findElementForNativeControl(params) {
                var position = parsePair(params.pos, ",");
                var size = parsePair(params.size, "x");
                if (!position || !size)
                    return null;

                var scale = window.devicePixelRatio || 1;
                var expectedLeft = position.x / scale;
                var expectedTop = position.y / scale;
                var expectedWidth = size.x / scale;
                var expectedHeight = size.y / scale;
                var best = null;
                var bestScore = 8;
                var elements = document.body ? document.body.getElementsByTagName("div") : [];

                for (var i = 0; i < elements.length; i++) {
                    var element = elements[i];
                    var rect = originalGetBoundingClientRect.call(element);
                    var width = rect.right - rect.left;
                    var height = rect.bottom - rect.top;
                    if (width <= 0 || height <= 0)
                        continue;

                    var score = Math.abs(rect.left - expectedLeft) +
                        Math.abs(rect.top - expectedTop) +
                        Math.abs(width - expectedWidth) +
                        Math.abs(height - expectedHeight);

                    if (score < bestScore) {
                        best = element;
                        bestScore = score;
                    }
                }

                return best;
            }

            function updateNativeControl(id, entry) {
                if (!originalWinset)
                    return;

                var element = entry.element;
                if (!element || !document.body || !document.body.contains(element)) {
                    element = findElementForNativeControl(entry.params);
                    if (element)
                        observeNativeControlElement(entry, element);
                }

                if (!element) {
                    sendNativeControlWinset(id, entry.params, entry);
                    return;
                }

                var scale = window.devicePixelRatio || 1;
                var rect = originalGetBoundingClientRect.call(element);
                var visible = getVisibleRect(element, rect);
                var params = copyParams(entry.params);

                if (visible.width <= 0 || visible.height <= 0) {
                    entry.lastRect = {
                        left: rect.left,
                        top: rect.top,
                        right: rect.right,
                        bottom: rect.bottom,
                        width: rect.right - rect.left,
                        height: rect.bottom - rect.top
                    };
                    entry.lastVisible = visible;
                    entry.lastSentParams = { parent: "" };
                    sendNativeControlWinset(id, { parent: "" }, entry);
                    return;
                }

                params.pos = Math.round(visible.left * scale) + "," + Math.round(visible.top * scale);
                params.size = Math.round(visible.width * scale) + "x" + Math.round(visible.height * scale);
                params["opendream-clip-offset"] = Math.round((visible.left - rect.left) * scale) + "," + Math.round((visible.top - rect.top) * scale);
                params["opendream-full-size"] = Math.round((rect.right - rect.left) * scale) + "x" + Math.round((rect.bottom - rect.top) * scale);

                entry.lastRect = {
                    left: rect.left,
                    top: rect.top,
                    right: rect.right,
                    bottom: rect.bottom,
                    width: rect.right - rect.left,
                    height: rect.bottom - rect.top
                };
                entry.lastVisible = visible;
                entry.lastSentParams = copyParams(params);
                entry.lastElementTag = element.tagName;
                entry.lastElementClass = element.className || "";

                sendNativeControlWinset(id, params, entry);
            }

            function removeNativeControl(id) {
                var entry = nativeControls[id];
                if (!entry) {
                    originalWinset.call(Byond, id, { parent: "" });
                    return;
                }

                requestAnimationFrame(function() {
                    var current = nativeControls[id];
                    var element = current && current.element;
                    if (element && document.body && document.body.contains(element)) {
                        updateNativeControl(id, current);
                        return;
                    }

                    if (current && current.resizeObserver)
                        current.resizeObserver.disconnect();

                    delete nativeControls[id];
                    originalWinset.call(Byond, id, { parent: "" });
                });
            }

            function scheduleNativeControlUpdate() {
                if (nativeControlFrame)
                    return;

                nativeControlFrame = requestAnimationFrame(function() {
                    nativeControlFrame = null;
                    updateNativeControls();
                });
            }

            function updateNativeControls() {
                for (var id in nativeControls) {
                    if (Object.prototype.hasOwnProperty.call(nativeControls, id))
                        updateNativeControl(id, nativeControls[id]);
                }
            }

            function updateNativeControlsForScroll() {
                scheduleNativeControlUpdate();
            }

            function installNativeControlWinsetHook() {
                if (!window.Byond || typeof Byond.winset !== "function") {
                    setTimeout(installNativeControlWinsetHook, 0);
                    return;
                }

                if (Byond.__opendreamNativeControlWinsetHook)
                    return;

                originalWinset = Byond.winset;
                Byond.__opendreamNativeControlWinsetHook = true;
                Byond.winset = function(id, params) {
                    updateOwnGeometry(id, params);

                    if (params && typeof params === "object" && params.pos && params.size) {
                        var entry = nativeControls[id] || {};
                        var measuredElement = performance.now() - lastMeasuredElementTime < 50
                            ? lastMeasuredElement
                            : null;
                        entry.params = copyParams(params);
                        var element = measuredElement || findElementForNativeControl(params) || entry.element;
                        if (element)
                            observeNativeControlElement(entry, element);
                        nativeControls[id] = entry;
                        ensureNativeControlMaintenance();
                        updateNativeControl(id, entry);
                        return;
                    }

                    if (params && typeof params === "object" && params.parent === "") {
                        removeNativeControl(id);
                        return;
                    }

                    return originalWinset.apply(this, arguments);
                };
            }

            installNativeControlWinsetHook();
            window.addEventListener("scroll", updateNativeControlsForScroll, true);
            window.addEventListener("resize", scheduleNativeControlUpdate);
        })();
        </script>
        """;

    private static readonly Dictionary<string, string> FileExtensionMimeTypes = new() {
        { "css", "text/css" },
        { "html", "text/html" },
        { "htm", "text/html" },
        { "png", "image/png" },
        { "svg", "image/svg+xml" },
        { "jpeg", "image/jpeg" },
        { "jpg", "image/jpeg" },
        { "js", "application/javascript" },
        { "json", "application/json" },
        { "ttf", "font/ttf" },
        { "woff2", "font/woff2" },
        { "txt", "text/plain" }
    };

    private const uint RefTypeMask = 0xFF000000;
    private const uint RefIdMask = 0x00FFFFFF;
    private const uint DreamResourceIconRefType = 0x0C000000;
    private const uint DreamResourceRefType = 0x27000000;

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private ITaskManager _taskManager = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IResourceManager _resourceManager = default!;
    [Dependency] private IClientNetManager _netManager = default!;
    [Dependency] private IDreamResourceManager _dreamResource = default!;

    private readonly ISawmill _sawmill = Logger.GetSawmill("opendream.browser");

    private PanelContainer _panel = default!;
    private WebViewControl _webView = default!;
    private Vector2i _geometryOrigin;

    /// <summary>
    /// Whether a winget result can be spliced into a JS literal as-is.
    ///
    /// Not a parser (System.Text.Json is blocked by the content sandbox), and it doesn't
    /// need one: structured values here only ever come from our own IDMFProperty.AsJson()
    /// implementations, so classifying the first token is enough to reject the raw DMF
    /// forms ("400,120", "640x480", "none") that are not JSON.
    /// </summary>
    private static bool LooksLikeJson(string value) {
        if (string.IsNullOrEmpty(value))
            return false;

        switch (value[0]) {
            case '{':
            case '[':
            case '"':
                return true;
        }

        if (value is "true" or "false" or "null")
            return true;

        // A bare number is JSON; "400,120" or "3x4" is not.
        var seenDot = false;
        for (var i = value[0] == '-' ? 1 : 0; i < value.Length; i++) {
            var c = value[i];
            if (c == '.' && !seenDot) {
                seenDot = true;
                continue;
            }

            if (c is < '0' or > '9')
                return false;
        }

        return true;
    }

    /// <summary>
    /// Surfaces a script error reported by <see cref="BrowserErrorShim"/>.
    /// </summary>
    /// <param name="query">The query portion of byond://odlog?text=...</param>
    private void HandleBrowserLog(string query) {
        var text = HttpUtility.ParseQueryString(query).Get("text");
        if (string.IsNullOrEmpty(text))
            return;

        if (text.StartsWith("probe:", StringComparison.Ordinal)) { // A test probe script's answer
            TestProbeHook.JsReplies.Enqueue(ControlDescriptor.Id.Value + " " + text.Substring(6));
            return;
        }

        _sawmill.Error($"[{ControlDescriptor.Id.Value}] {text}");
    }

    /// <summary>The ids a page names this control by in a winset: "tooltip", "mainwindow.tooltip"</summary>
    private string SelfIdsJson() {
        static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        var id = ControlDescriptor.Id.Value;
        var json = Quote(id);
        if (Window?.Id.Value is { Length: > 0 } window)
            json += "," + Quote(window + "." + id);
        return "[" + json + "]";
    }

    private Stream AddBrowserShims(Stream stream) {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
        var html = reader.ReadToEnd();
        var skipStorageShim = _cfg.GetCVar(OpenDreamCVars.DisableBrowserStorageShim);

        if (html.Contains("window.__opendreamStorageShim", StringComparison.Ordinal) &&
            html.Contains("window.__opendreamGeometryShim", StringComparison.Ordinal) &&
            html.Contains("window.__opendreamErrorShim", StringComparison.Ordinal) &&
            html.Contains("window.__opendreamLoadShim", StringComparison.Ordinal) &&
            html.Contains("window.__opendreamKeyShim", StringComparison.Ordinal) &&
            html.Contains("window.__opendreamByondApi", StringComparison.Ordinal))
            return new MemoryStream(Encoding.UTF8.GetBytes(html));

        var shims = string.Empty;
        // First, so it is installed before anything else on the page can throw.
        if (!html.Contains("window.__opendreamErrorShim", StringComparison.Ordinal))
            shims += BrowserErrorShim;
        if (!html.Contains("window.__opendreamLoadShim", StringComparison.Ordinal))
            shims += BrowserLoadShim;
        if (!html.Contains("window.__opendreamKeyShim", StringComparison.Ordinal))
            shims += BrowserKeyShim;
        if (!html.Contains("window.__opendreamByondApi", StringComparison.Ordinal))
            shims += BrowserByondApiShim;
        if (!html.Contains("window.__odSelfSize", StringComparison.Ordinal))
            shims += BrowserSelfSizeShimTemplate.Replace("__OPENDREAM_SELF_IDS__", SelfIdsJson(), StringComparison.Ordinal);
        if (!skipStorageShim && !html.Contains("window.__opendreamStorageShim", StringComparison.Ordinal))
            shims += BrowserStorageShim;
        if (!_cfg.GetCVar(OpenDreamCVars.DisableBrowserGeometryShim) &&
            !html.Contains("window.__opendreamGeometryShim", StringComparison.Ordinal)) {
            var screenSize = GetScreenSize();

            shims += BrowserGeometryShimTemplate
                .Replace("__OPENDREAM_GEOMETRY_X__", _geometryOrigin.X.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__OPENDREAM_GEOMETRY_Y__", _geometryOrigin.Y.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__OPENDREAM_SCREEN_W__", screenSize.X.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__OPENDREAM_SCREEN_H__", screenSize.Y.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        var insertIndex = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
        if (insertIndex >= 0) {
            insertIndex += "<head>".Length;
            html = html.Insert(insertIndex, shims);
        } else {
            html = shims + html;
        }

        return new MemoryStream(Encoding.UTF8.GetBytes(html));
    }

    public ControlBrowser(ControlDescriptor controlDescriptor, ControlWindow window)
        : base(controlDescriptor, window) {
        IoCManager.InjectDependencies(this);
    }

    /// <summary>Find in page (ControlBrowser.Find.Fork.cs) needs our engine fork</summary>
    partial void SetUpFind();

    protected override Control CreateUIElement() {
        _panel = new PanelContainer {
            Children = {
                // Opaque white as WebView2's default: a page with color-scheme dark then gets its dark canvas.
                // inner-background-color: transparent keeps the page clear (/tg/'s escape menu, TG-1).
                (_webView = new WebViewControl {PageBackground = PageBackgroundFor(), OwnerHidden = !_windowShown, AlwaysActive = true})
            }
        };
        _panel.AddChild(new FrameWatchControl(this, _webView));
        SetUpFind();

        _webView.AddResourceRequestHandler(RequestHandler);
        _webView.AddBeforeBrowseHandler(BeforeBrowseHandler);
        _webView.OnVisibilityChanged += (args) => {
            if (args.Visible) {
                OnShowEvent();
            } else {
                OnHideEvent();
            }
        };

        if(ControlDescriptor.IsVisible.Value)
            OnShowEvent();
        else
            OnHideEvent();

        return _panel;
    }

    public override void Focus() {
        if (!_webView.Disposed)
            _webView.GrabKeyboardFocus();
    }

    // Read the live keyboard focus, not the last winset. /tg/'s Tab macro toggles with
    // "browseroutput.focus=true ? map.focus=true : browseroutput.focus=true".
    public override bool TryGetProperty(string property, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IDMFProperty? value) {
        if (property == "focus") {
            value = new DMFPropertyBool(_webView is { Disposed: false } view && view.HasKeyboardFocus());
            return true;
        }

        return base.TryGetProperty(property, out value);
    }

    protected override void UpdateElementDescriptor() {
        base.UpdateElementDescriptor();

        // BYOND: none is white, transparent shows what is under the control (the page's own clear parts too)
        var inner = ((ControlDescriptorBrowser)ControlDescriptor).InnerBackgroundColor;
        _panelStyle = inner.IsTransparent ? new StyleBoxEmpty()
            : new StyleBoxFlat(inner.Value == Color.Transparent ? Color.White : inner.Value);
        _webView.PageBackground = PageBackgroundFor(); // Used when the browser starts next

        var visible = ControlDescriptor.IsVisible.Value;
        if (visible && !_descriptorVisible && _webView.PaintCount > 0)
            StartShowHold();
        _descriptorVisible = visible;
        _panel.PanelOverride = _showHold ? new StyleBoxEmpty() : _panelStyle;
    }

    private StyleBox? _panelStyle;
    private bool _descriptorVisible;
    private bool _showHold;
    private int _showHoldMark;
    private readonly System.Diagnostics.Stopwatch _showHoldClock = new();
    private const long ShowHoldMaxMs = 300, ShowHoldSameMs = 100;

    /// <summary>
    /// UI-42: a hidden browser shown again (/tg/'s and TGMC's tooltip, at a new size for its new text) drew its last
    /// frame first, of the old text and size, scaled to the new size, on the white panel: a flash each mouse-over.
    /// It now shows nothing until the page paints at the control's size (at most ShowHoldMaxMs).
    /// </summary>
    private void StartShowHold() {
        _showHold = true;
        _showHoldMark = _webView.PaintCount;
        _showHoldClock.Restart();
        _webView.SkipStaleFrames = true;
    }

    /// <summary>Each frame while shown: ends the hold once a frame at the control's size was painted</summary>
    private void UpdateShowHold() {
        if (!_showHold)
            return;

        // A page that did not change paints no new frame: its last frame at this size is then the right one
        var ms = _showHoldClock.ElapsedMilliseconds;
        var painted = PaintedAtViewSize && (_webView.PaintCount > _showHoldMark || ms >= ShowHoldSameMs);
        if (!painted && ms < ShowHoldMaxMs)
            return;

        _showHold = false;
        _webView.SkipStaleFrames = false;
        _panel.PanelOverride = _panelStyle;
    }

    /// <summary>The browser's opaque page background (BYOND: none is white), or null (clear) for transparent</summary>
    private Color? PageBackgroundFor() {
        var inner = ((ControlDescriptorBrowser)ControlDescriptor).InnerBackgroundColor;
        if (inner.IsTransparent)
            return null;
        return inner.Value == Color.Transparent ? Color.White : inner.Value;
    }

    /// <summary>
    /// Raised when the page requests a native window drag (mousedown on a TGUI titlebar).
    /// </summary>
    public event Action? NativeDragStarted;

    /// <summary>
    /// Raised when the page reports the drag's button release.
    /// </summary>
    public event Action? NativeDragEnded;

    /// <summary>
    /// Raised when the page's load event fires.
    /// </summary>
    public event Action? PageLoaded;

    /// <summary>
    /// Raised when a script changes the title of a loaded page.
    /// </summary>
    public event Action? PageTitleChanged;

    /// <summary>The loaded page's title text (empty when it has none). Set before PageLoaded.</summary>
    public string? PageTitle { get; private set; }

    private void HandleNativeDragBeacon(string query) {
        var what = HttpUtility.ParseQueryString(query).Get("e");

        // Beacons arrive on a CEF thread, where Robust's thread-local IoC (and most of
        // Robust) is off-limits - marshal to the game thread before anyone acts on this.
        _taskManager.RunOnMainThread(() => {
            if (what == "start")
                NativeDragStarted?.Invoke();
            else
                NativeDragEnded?.Invoke();
        });
    }

    private static int _injectionSequence;

    /// <summary>Test probe "js": runs a script in the page</summary>
    public void TestRunScript(string script) => InjectScript(script, "test");

    /// <summary>Test probe "zoom wheel": the middle of the page, in window pixels</summary>
    public Robust.Shared.Map.ScreenCoordinates? TestPageMiddle =>
        _webView.Disposed || _webView.Root?.Window is not { } window
            ? null
            : new(_webView.GlobalPixelPosition + _webView.PixelSize / 2, window.Id);

    /// <summary>Test probe "zoom": the page zoom level (CEF scale, 0 is 100%)</summary>
    public double TestZoomLevel {
        get => _webView.Disposed ? 0 : _webView.ZoomLevel;
        set {
            if (!_webView.Disposed)
                _webView.ZoomLevel = value;
        }
    }

    /// <summary>
    /// Central funnel for every script we inject into this browser.
    ///
    /// A syntax error in an injected script cannot be caught by anything inside that script
    /// (the try/catch wrapper never compiles), and the browser masks it as "Script error."
    /// at :0. Sequence-logging each injection lets a masked error in the log be correlated
    /// with the exact script that preceded it.
    /// </summary>
    private void InjectScript(string script, string context) {
        if (_webView.Disposed)
            return;

        var sequence = Interlocked.Increment(ref _injectionSequence);
        // Verbose: tg's stat panel and chat pings made 90 % of a 10 MB client log in 50 minutes (LOG-4)
        if (_sawmill.IsLogLevelEnabled(LogLevel.Verbose))
            _sawmill.Verbose($"inject #{sequence} ({context}) [{ControlDescriptor.Id.Value}]: {script[..Math.Min(script.Length, 400)]}");

        try {
            _webView.ExecuteJavaScript(script);
        } catch (Exception e) when (e.GetType().Name == "ObjectDisposedException") {
            // The window can close while injected scripts are still queued.
        } catch (InvalidOperationException e) {
            _sawmill.Debug($"Ignoring injected script ({context}) to an unavailable web view: {e.Message}");
        }
    }

    public override void Output(string value, string? jsFunction) {
        // Text with no function is the new page, as browse() to this control
        if (jsFunction == null) {
            SetFileSource(_dreamResource.CreateCacheFile($"output_{ControlDescriptor.Id.Value}_{++_outputPages}.html", value));
            return;
        }

        InjectScript(BrowserBridgeScript.FormatOutputCall(jsFunction, value), "output");
    }

    private static int _outputPages;

    public void SetFileSource(ResPath? filepath) {
        ResetFrameWatch();
        if (filepath != null) {
            _webView.AlwaysActive = true; // A hidden popup's browser was shut down, see ShutdownBrowser()
            LayOutAtSkinSize();
            // hostname must be the localhost IP for TGUI to work properly
            _webView.Url = "http://127.0.0.1/" + filepath;
        } else {
            _webView.Url = "about:blank";
        }
    }

    /// <summary>
    /// A browser on a pane that is not shown was never laid out: its page got a 1x1 px view. BYOND lays the page out
    /// at the control's size. TGMC's chat loads hidden and finds its scroll box at its first render; at 1x1 it
    /// found none and did not scroll (T19). The web view keeps this size while the control has none.
    /// </summary>
    private void LayOutAtSkinSize() {
        if (_panel.IsInsideTree || _panel.Size != Vector2.Zero)
            return;

        var size = _panel.SetSize;
        if (size.X <= 0 || size.Y <= 0)
            return;

        _panel.Measure(size);
        _panel.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
    }

    public void ShutdownBrowser() {
        _webView.Url = "about:blank";
        _webView.AlwaysActive = false;
    }

    /// <summary>After a native drag: TGUI stores the window's place, as at the end of its own drag</summary>
    public void StoreTguiGeometry() => InjectScript("window.__odStoreGeometry && window.__odStoreGeometry();", "store-geometry");

    public void SetGeometryOrigin(Vector2i position, bool onlyIfChanged = false) {
        if (onlyIfChanged && position == _geometryOrigin)
            return;

        _geometryOrigin = position;
        var screenSize = GetScreenSize();

        InjectScript("window.__opendreamGeometryShim && window.__opendreamGeometryShim.set(" +
                     $"{position.X.ToString(CultureInfo.InvariantCulture)}, {position.Y.ToString(CultureInfo.InvariantCulture)}, " +
                     $"{screenSize.X.ToString(CultureInfo.InvariantCulture)}, {screenSize.Y.ToString(CultureInfo.InvariantCulture)});", "geometry");
    }

    /// <summary>
    /// The size reported as window.screen inside offscreen-rendered pages.
    ///
    /// TGUI "windows" are panels inside the game window, and TGUI both clamps and centers
    /// them against screen.availWidth/Height - so the game window's client area is the
    /// correct "screen". Reporting the monitor here centered popups against the desktop,
    /// shoving them off-center whenever the client wasn't fullscreen.
    /// </summary>
    private Vector2i GetScreenSize() {
        var mainWindow = _clyde.MainWindow.Size;
        if (mainWindow.X > 0 && mainWindow.Y > 0)
            return mainWindow;

        // No window yet (headless?) - anything positive beats a zero-sized "screen".
        return new Vector2i(1920, 1080);
    }

    /// <summary>Test probe "cefguards off": a page's byond:// navigation runs its game work on the browser's thread,
    /// as with no guard (shows the cefthread case fails)</summary>
    public static bool CefGuardsOff;

    /// <summary>Test probe: page navigations whose game work ran off the game thread (must stay 0)</summary>
    public static int OffThreadNavigations;

    private void BeforeBrowseHandler(IBeforeBrowseContext context) {
        // An exception in here will freeze up / crash CEF, so catch any
        try {
            Uri newUri = new Uri(context.Url);

            // A "?..." link to a page of ours is a topic (the shim takes most first, see isTopicLink). Not by the
            // browser's live address: it can lag behind or be another frame's, and the page then reloaded.
            var path = newUri.AbsolutePath;
            bool isLocalTopicNavigation = newUri is { Scheme: "http", Host: "127.0.0.1" } &&
                newUri.Query.Length > 1 &&
                (path == "/" || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));

            if (newUri.Scheme == "byond" || isLocalTopicNavigation) {
                context.DoCancel();
                // With the browser on its own thread this runs there: the game work goes to the game thread, in order
                var url = context.Url;
                if (WebViewControl.BrowserThreaded && !CefGuardsOff)
                    _taskManager.RunOnMainThread(() => HandleByondNavigation(newUri, url));
                else
                    HandleByondNavigation(newUri, url);
            }
        } catch (Exception e) {
            _sawmill.Error($"Exception in BeforeBrowseHandler: {e}");
        }
    }

    /// <summary>A page went to a byond:// address (or a topic link of the page's own server)</summary>
    private void HandleByondNavigation(Uri newUri, string url) {
        if (!WebViewControl.OnGameThread)
            System.Threading.Interlocked.Increment(ref OffThreadNavigations);
        switch (newUri.Host) {
            case "winset":
                HandleEmbeddedWinset(newUri.Query);
                return;
            case "winget":
                HandleEmbeddedWinget(newUri.Query);
                return;
            case "odlog":
                HandleBrowserLog(newUri.Query);
                return;
            case "oddrag":
                HandleNativeDragBeacon(newUri.Query);
                return;
            default: {
                if (url.Contains('#')) // BYOND sends no topic for a link with a fragment
                    return;

                // byond://host:port is a server: BYOND joins it (tgchat's relaunch button)
                if (newUri.Scheme == "byond" && newUri.Port > 0 && newUri.Query == string.Empty) {
                    var address = $"{newUri.Host}:{newUri.Port}";
                    _taskManager.RunOnMainThread(() => InterfaceManager.Reconnect(address, relaunch: true));
                    return;
                }

                var queryStart = url.IndexOf('?');
                var msg = new MsgTopic { Query = queryStart >= 0 ? url[queryStart..] : newUri.Query };
                OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
                _netManager.ClientSendMessage(msg);
                return;
            }
        }
    }

    private void RequestHandler(IRequestHandlerContext context) {
        // An exception in here will crash RT (and not log it because it's uncaught)
        try {
            Uri newUri = new Uri(context.Url);

            // The shims report through an <img> src, which arrives here as a resource
            // request rather than as a navigation, so BeforeBrowseHandler never sees it.
            if (newUri.Scheme == "byond") {
                switch (newUri.Host) {
                    case "odlog":
                        HandleBrowserLog(newUri.Query);
                        context.DoCancel();
                        return;
                    case "oddrag":
                        HandleNativeDragBeacon(newUri.Query);
                        context.DoCancel();
                        return;
                    case "odloaded":
                        // Arrives on a CEF thread, see HandleNativeDragBeacon
                        var pageTitle = HttpUtility.ParseQueryString(newUri.Query).Get("title");
                        _taskManager.RunOnMainThread(() => {
                            PageTitle = pageTitle;
                            PageLoaded?.Invoke();
                        });
                        context.DoCancel();
                        return;
                    case "odtitle":
                        var newTitle = HttpUtility.ParseQueryString(newUri.Query).Get("title");
                        _taskManager.RunOnMainThread(() => {
                            PageTitle = newTitle;
                            PageTitleChanged?.Invoke();
                        });
                        context.DoCancel();
                        return;
                    case "odwinget": { // window.BYOND, see BrowserByondApiShim
                        var query = newUri.Query;
                        _taskManager.RunOnMainThread(() => HandleEmbeddedWinget(query));
                        context.DoCancel();
                        return;
                    }
                    case "odwinset": {
                        var query = newUri.Query;
                        _taskManager.RunOnMainThread(() => HandleEmbeddedWinset(query));
                        context.DoCancel();
                        return;
                    }
                    case "odnav": { // A byond:// navigation the page's shim stopped and sent here, see BrowserByondApiShim
                        var navUrl = HttpUtility.ParseQueryString(newUri.Query).Get("url");
                        if (navUrl != null) {
                            var navUri = new Uri(navUrl); // The try of RequestHandler takes a bad address
                            _taskManager.RunOnMainThread(() => HandleByondNavigation(navUri, navUrl));
                        }
                        context.DoCancel();
                        return;
                    }
                    case "odtopic": {
                        var query = newUri.Query;
                        _taskManager.RunOnMainThread(() => {
                            OpenDreamClient.Input.MouseInputSystem.FlushPendingInput();
                            _netManager.ClientSendMessage(new MsgTopic { Query = query });
                        });
                        context.DoCancel();
                        return;
                    }
                }
            }

            if (newUri is {Scheme: "http", Host: "127.0.0.1"}) {
                var resource = new ResPath(newUri.AbsolutePath);
                var path = Uri.UnescapeDataString(resource.CanonPath); // Files are saved under decoded names. Keeps "+".
                var iconUrl = newUri.Query != string.Empty && TryParseResourceRef(newUri.AbsolutePath, out _);
                var now = resource.Filename.Equals("favicon.ico", StringComparison.OrdinalIgnoreCase) ||
                          (!iconUrl && _resourceManager.UserData.Exists(_dreamResource.GetCacheFilePath(path)));
                if (now) {
                    var (stream, mimeType, status) = ServeLocalFile(newUri, resource, path, iconUrl);
                    context.DoRespondStream(stream, mimeType, status);
                } else {
                    // On CEF's IO thread: a wait here for a file on its way held up every request of every page
                    context.DoRespondStreamLater(() => ServeLocalFile(newUri, resource, path, iconUrl));
                }
            }
        } catch (Exception e) {
            _sawmill.Error($"Exception in RequestHandler: {e}");
            context.DoCancel();
        }
    }

    private (Stream Stream, string MimeType, HttpStatusCode Status) ServeLocalFile(Uri newUri, ResPath resource,
        string path, bool iconUrl) {
        Stream stream;
        HttpStatusCode status;
        if (resource.Filename.Equals("favicon.ico", StringComparison.OrdinalIgnoreCase)) {
            stream = Stream.Null;
            status = HttpStatusCode.NotFound;
        } else if (TryServeIconResourceUrl(newUri, out stream)) {
            status = HttpStatusCode.OK;
        } else if (!_dreamResource.EnsureCacheFile(path)) {
            stream = Stream.Null;
            status = HttpStatusCode.NotFound;
        } else {
            try {
                // Shared read: the cache file may be rewritten while a browser holds it open.
                stream = _resourceManager.UserData.Open(
                    _dreamResource.GetCacheFilePath(path),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                status = HttpStatusCode.OK;
            } catch (FileNotFoundException) {
                stream = Stream.Null;
                status = HttpStatusCode.NotFound;
            } catch (Exception e) {
                _sawmill.Error($"Exception while loading file from {path}:\n{e}");
                stream = Stream.Null;
                status = HttpStatusCode.InternalServerError;
            }
        }

        var mimeType = iconUrl
            ? "image/png"
            : FileExtensionMimeTypes.GetValueOrDefault(resource.Extension, "application/octet-stream");
        if (status == HttpStatusCode.OK && mimeType == "text/html")
            stream = AddBrowserShims(stream);

        return (stream, mimeType, status);
    }

    private bool TryServeIconResourceUrl(Uri uri, out Stream stream) {
        stream = Stream.Null;

        if (uri.Query == string.Empty || !TryParseResourceRef(uri.AbsolutePath, out var resourceId))
            return false;

        DMIResource? dmi = null;
        TaskCompletionSource loadedResource = new();

        // On a CEF thread: the resource manager and its timers are game thread only
        _taskManager.RunOnMainThread(() => {
            try {
                _dreamResource.LoadResourceAsync<DMIResource>(resourceId, resource => {
                    dmi = resource;
                    loadedResource.TrySetResult();
                });
            } catch (Exception e) {
                _sawmill.Error($"Loading icon resource {resourceId} for browser image {uri} failed: {e}");
                loadedResource.TrySetResult();
            }
        });

        if (!loadedResource.Task.Wait(TimeSpan.FromSeconds(5))) {
            _sawmill.Error($"Timed out loading icon resource {uri.AbsolutePath} for browser image {uri}");
            return false;
        }

        var queryParams = HttpUtility.ParseQueryString(uri.Query);
        var state = dmi == null ? null : BrowserIconUrl.State(uri.Query, dmi.Description.States.ContainsKey);
        var direction = ParseIconDirection(queryParams.Get("dir"));
        var frame = ParseIconFrame(queryParams.Get("frame"));

        if (dmi == null) {
            _sawmill.Error($"Browser icon resource {uri.AbsolutePath} resolved to null for {uri}");
            return false;
        }

        var movement = string.Equals(queryParams.Get("movement"), "true", StringComparison.OrdinalIgnoreCase) ||
                       queryParams.Get("movement") == "1";
        var png = dmi.GetStateAsPng(state, direction, frame, movement);
        if (png == null) {
            _sawmill.Error($"Browser icon resource {uri.AbsolutePath} could not render state=\"{state}\" dir={direction} frame={frame + 1} for {uri}. Known states: {dmi.DescribeStatesForLog()}");
            return false;
        }

        _sawmill.Verbose($"Served browser icon resource {uri.AbsolutePath} state=\"{state}\" dir={direction} frame={frame + 1} length={png.Length}");

        stream = new MemoryStream(png);
        return true;
    }

    private static bool TryParseResourceRef(string path, out int resourceId) {
        resourceId = 0;
        var resourceRef = Uri.UnescapeDataString(path).TrimStart('/');

        if (!resourceRef.StartsWith('[') || !resourceRef.EndsWith(']'))
            return false;

        var refText = resourceRef[1..^1];
        if (!refText.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(refText[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var refValue))
            return false;

        var refType = refValue & RefTypeMask;
        if (refType is not (DreamResourceIconRefType or DreamResourceRefType))
            return false;

        resourceId = (int)(refValue & RefIdMask);
        return true;
    }

    private static AtomDirection ParseIconDirection(string? direction) {
        if (!byte.TryParse(direction, NumberStyles.Integer, CultureInfo.InvariantCulture, out var directionValue))
            return AtomDirection.South;

        return (AtomDirection)directionValue;
    }

    private static int ParseIconFrame(string? frame) {
        if (!int.TryParse(frame, NumberStyles.Integer, CultureInfo.InvariantCulture, out var frameValue))
            return 0;

        // BYOND icon URL helpers use 1-based frame numbers.
        return Math.Max(frameValue - 1, 0);
    }

    /// <summary>
    /// Handles an embedded winset
    /// <code>byond://winset?command=.quit</code>
    /// </summary>
    /// <param name="query">The query portion of the embedded winset</param>
    private void HandleEmbeddedWinset(string query) {
        _bridgeClock.Restart();
        // Strip the question mark out before parsing
        // Also replace ';' with '&' because they're both usable here
        var queryParams = HttpUtility.ParseQueryString(query.Substring(1).Replace(';', '&'));

        // The control is "id". BYOND does not know "element", so it is a property name like any other.
        string? element = queryParams.Get("id");
        queryParams.Remove("id");

        // Each value goes in quotes, so a decoded "&" or ";" stays in the value
        var winsets = new List<string>();
        foreach (var paramKey in queryParams.AllKeys) {
            if (paramKey == null || queryParams[paramKey] is not { } paramValue)
                continue;

            paramValue = PageSizeToUnits(element, paramKey, paramValue);
            winsets.Add($"{paramKey}=\"{paramValue.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"");
        }

        var modifiedQuery = string.Join(';', winsets);

        // We can finally call winset
        InterfaceManager.WinSetFromServer(element, modifiedQuery);
    }

    /// <summary>
    /// A size a page sets on a skin control is in display pixels: the page multiplies CSS pixels by
    /// devicePixelRatio, which is the UI scale here (TGMC's tgui-say at 1.25 set 288.75x37.5 for 231x30 CSS px,
    /// and the window got 1.25 times too big for the page). Skin sizes are UI units, so divide by the scale.
    /// A browse() popup does this itself (BrowsePopup.SetProperty).
    /// </summary>
    private string PageSizeToUnits(string? element, string key, string value) {
        var scale = _webView.UIScale;
        if (Math.Abs(scale - 1) < 0.001f || !(key == "size" || key.EndsWith(".size", StringComparison.Ordinal)))
            return value;

        var target = key == "size" ? element : key.Substring(0, key.Length - 5);
        if (string.IsNullOrEmpty(target) ||
            (InterfaceManager is DreamInterfaceManager manager && manager.TryGetBrowsePopup(target.Split('.')[0], out _)))
            return value;

        // MISC-52: an OS window takes display pixels itself
        if (InterfaceManager.FindElementWithId(target) is ControlWindow { WindowDescriptor.IsPane.Value: false })
            return value;

        var parts = value.Split('x');
        if (parts.Length != 2 || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
            return value;

        return MathF.Round(w / scale).ToString(CultureInfo.InvariantCulture) + "x" +
               MathF.Round(h / scale).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Handles an embedded winget
    /// </summary>
    /// <param name="query">The query portion of the embedded winget</param>
    // Example: byond://winget?id=browseroutput&property=size&callback=JSFunction
    // (Not in the XML comment because '&' breaks that apparently)
    private void HandleEmbeddedWinget(string query) {
        _bridgeClock.Restart();
        // Strip the question mark out before parsing
        // Also replace ';' with '&' because they're both usable here
        var queryParams = HttpUtility.ParseQueryString(query.Substring(1).Replace(';', '&'));

        // No id is a global winget, such as "windows"
        var elementId = queryParams.Get("id") ?? string.Empty;
        if (queryParams.Get("property") is not { } property ||
            queryParams.Get("callback") is not { } callback) {
            _sawmill.Error($"Required arg 'property' or 'callback' not provided in embedded winget ({query})");
            return;
        }

        // tg/TGUI's Byond.winget('output') asks for "*" but uses only the size field
        // to resize the browseroutput pane. Keep that legacy shape instead of handing
        // the browser a huge descriptor object that changes the panel layout path.
        var outputSizeOnly = elementId == "output" && property == "*";
        if (outputSizeOnly)
            property = "size";

        // Multiple properties can be queried in a single winget with "&property=size,view-size"
        var properties = property.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string json;
        if (outputSizeOnly) {
            json = $"{{ \"size\": \"{HttpUtility.JavaScriptStringEncode(InterfaceManager.WinGet(elementId, "size"))}\" }}";
        } else if (properties.Length == 1 && properties[0] == "*" && !elementId.Contains(',') && !elementId.EndsWith(".*")) {
            json = InterfaceManager.WinGet(elementId, "*", forceJson: true);
        } else {
            json = BuildWingetJson(elementId, properties);
        }

        // Execute the callback
        InjectScript(BrowserBridgeScript.WrapInjectedCall(callback, json), "winget-callback");
    }

    /// <summary>
    /// A winget result as BYOND gives a browser: a key per property, "element.property" keys for more than one
    /// element, typed values, and no key for a property the element does not have.
    /// </summary>
    private string BuildWingetJson(string elementIds, string[] properties) {
        var ids = new List<string>();
        foreach (var id in elementIds.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
            if (!id.EndsWith(".*", StringComparison.Ordinal)) {
                ids.Add(id);
                continue;
            }

            // "window.*" is the window and each of its controls
            var windowId = id[..^2];
            ids.Add(windowId);
            if (InterfaceManager.FindElementWithId(windowId) is ControlWindow window)
                foreach (var control in window.ChildControls)
                    ids.Add($"{windowId}.{control.Id.Value}");
        }

        var prefixed = ids.Count != 1 || elementIds.Contains(".*", StringComparison.Ordinal);
        var json = new StringBuilder("{");
        void Add(string key, string value) {
            if (json.Length > 1)
                json.Append(',');
            json.Append('"').Append(HttpUtility.JavaScriptStringEncode(key)).Append("\":").Append(value);
        }

        if (ids.Count == 0) { // Global wingets, such as "windows"
            foreach (var property in properties)
                Add(property, $"\"{HttpUtility.JavaScriptStringEncode(InterfaceManager.WinGet("", property))}\"");
        }

        foreach (var id in ids) {
            // A popup's window gives its geometry in display pixels (see BrowsePopup). Its pos was the skin's 0,0:
            // tgui's screen offset was then minus the window's place, and a stored place opened that far up-left.
            if (InterfaceManager is DreamInterfaceManager manager && manager.TryGetBrowsePopup(id, out var popup)) {
                foreach (var property in properties) {
                    if (popup.TryGetProperty(property, out var value) && value != null)
                        Add(prefixed ? $"{id}.{property}" : property, WingetValueJson(popup.WindowElement, property, value));
                }

                continue;
            }

            var element = InterfaceManager.FindElementWithId(id);
            if (element == null) {
                foreach (var property in properties)
                    Add(prefixed ? $"{id}.{property}" : property, "\"\"");
                continue;
            }

            foreach (var property in properties) {
                if (!element.TryGetProperty(property, out var value))
                    continue;

                Add(prefixed ? $"{id}.{property}" : property, WingetValueJson(element, property, value));
            }
        }

        return json.Append('}').ToString();
    }

    private static string WingetValueJson(InterfaceElement element, string property, IDMFProperty value) {
        switch (value) {
            case DMFPropertyBool b:
                return b.Value ? "true" : "false";
            case DMFPropertyNum n:
                return n.AsRaw();
            case DMFPropertySize size:
                return $"{{\"x\":{size.X},\"y\":{size.Y}}}";
            case DMFPropertyPos pos:
                return $"{{\"x\":{pos.X},\"y\":{pos.Y}}}";
            case DMFPropertyVec2 vec:
                return $"{{\"x\":{vec.X},\"y\":{vec.Y}}}";
            case DMFPropertyColor color: {
                // "none" is the control's default color
                var isDefault = color.Value == Color.Transparent;
                var shown = isDefault ? DefaultColor(element, property) : color.Value;
                var css = shown.ToHexNoAlpha().ToLowerInvariant();
                var text = isDefault ? "none" : color.AsRaw();
                return $"{{\"value\":\"{text}\",{(isDefault ? "\"isDefault\":true," : "")}\"red\":{shown.RByte},\"green\":{shown.GByte}," +
                       $"\"blue\":{shown.BByte},\"alpha\":{shown.AByte},\"css\":\"{css}\"}}";
            }
            default:
                return $"\"{HttpUtility.JavaScriptStringEncode(value.AsRaw())}\"";
        }
    }

    /// <summary>The color a control shows for "none"</summary>
    private static Color DefaultColor(InterfaceElement element, string property) {
        var isMap = element is ControlMap;
        return property switch {
            "background-color" => isMap ? Color.Black : new Color(240, 240, 240),
            "text-color" => isMap ? Color.White : Color.Black,
            _ => Color.Black
        };
    }

    /// <summary>
    /// PERF-16: the OS window of the control is shown or not (the UI tree does not know it). A browser not shown
    /// paints 10 frames a second, not 60 (/tg/'s hidden tgui_say window painted 62 frames a second).
    /// </summary>
    internal void SetWindowShown(bool shown) {
        _windowShown = shown;
        if (_webView != null)
            _webView.OwnerHidden = !shown;
    }

    private bool _windowShown = true;

    /// <summary>Test probe: the window is shown, as SetWindowShown was last told</summary>
    internal bool WindowShown => _windowShown;

    private void OnShowEvent() {
        ControlDescriptorBrowser controlDescriptor = (ControlDescriptorBrowser)ControlDescriptor;
        if (!string.IsNullOrWhiteSpace(controlDescriptor.OnShowCommand.Value)) {
            InterfaceManager.RunCommand(controlDescriptor.OnShowCommand.AsRaw());
        }
    }

    private void OnHideEvent() {
        ControlDescriptorBrowser controlDescriptor = (ControlDescriptorBrowser)ControlDescriptor;
        if (!string.IsNullOrWhiteSpace(controlDescriptor.OnHideCommand.Value)) {
            InterfaceManager.RunCommand(controlDescriptor.OnHideCommand.AsRaw());
        }
    }
}

public sealed class BrowseWinCommand : IConsoleCommand {
    public string Command => "browsewin";
    public string Description => "";
    public string Help => "";

    public void Execute(IConsoleShell shell, string argStr, string[] args) {
        if (args.Length != 1) {
            shell.WriteError("Incorrect amount of arguments! Must be a single one.");
            return;
        }

        var parameters = new BrowserWindowCreateParameters(1280, 720) {Url = args[0]};

        var cef = IoCManager.Resolve<IWebViewManager>();
        cef.CreateBrowserWindow(parameters);
    }
}
