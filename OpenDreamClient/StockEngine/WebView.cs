using System.IO;
using System.Net;
using Robust.Client.WebView;

namespace OpenDreamClient.StockEngine;

/// <summary>
/// Web view members of our engine fork. Here pages paint on the game thread, a page has the browser's own background
/// while it loads, hidden pages paint at full rate, and page zoom is the browser's.
/// </summary>
public static class StockWebView {
    private static int _paints;

    extension(WebViewControl view) {
        public static bool BrowserThreaded => false;

        public static bool OnGameThread => true;

        public Color? PageBackground {
            get => null;
            set { }
        }

        public bool OwnerHidden {
            get => false;
            set { }
        }

        public bool SkipStaleFrames {
            get => false;
            set { }
        }

        public double ZoomLevel {
            get => 0;
            set { }
        }

        /// <summary>
        /// No paint count here: each read is a new paint, so the code that waits for a fresh frame (popups, a pane
        /// shown again) does not wait.
        /// </summary>
        public int PaintCount => ++_paints;

        /// <summary>Taken as painted at the control's size</summary>
        public Vector2i PaintedSize => view.PixelSize;

        public void RepaintPage() { }
    }

    /// <summary>Answered now, on the browser's IO thread</summary>
    extension(IRequestHandlerContext context) {
        public void DoRespondStreamLater(Func<(Stream Stream, string ContentType, HttpStatusCode Code)> respond) {
            var (stream, contentType, code) = respond();
            context.DoRespondStream(stream, contentType, code);
        }
    }
}
