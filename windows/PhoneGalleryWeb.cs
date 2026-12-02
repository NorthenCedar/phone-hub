using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace NorthCedar.PhoneHub
{
    public sealed class WebGalleryCommand : EventArgs
    {
        public string Name { get; }
        public int[] Indices { get; }
        public string[] FilePaths { get; }
        internal WebGalleryCommand(string name, int[] indices = null, string[] filePaths = null)
        {
            Name = name;
            Indices = indices ?? Array.Empty<int>();
            FilePaths = filePaths ?? Array.Empty<string>();
        }
    }

    public sealed class WebGalleryLabel
    {
        public string Text { get; set; } = "";
    }

    public sealed class WebGalleryButton
    {
        public bool Enabled { get; set; } = true;
        public bool Visible { get; set; } = true;
        public bool Current { get; set; }
        public string Tag { get; set; }
    }

    public sealed class WebGalleryPreview
    {
        public Bitmap Image { get; set; }
    }

    public sealed class WebGalleryAlbums
    {
        internal string[] Names = Array.Empty<string>();
        internal string[] Counts = Array.Empty<string>();
        internal bool Dirty = true;
        private int selected = -1;
        public bool Enabled { get; set; } = true;
        public bool HighlightSelection { get; set; } = true;
        public int SelectedIndex
        {
            get => selected;
            set
            {
                if (value == selected || value < -1 || value >= Names.Length) return;
                selected = value;
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public event EventHandler SelectedIndexChanged;

        public void SetAlbums(string[] names, string[] counts, int selection)
        {
            if (names.Length != counts.Length) throw new ArgumentException("相册名称与照片数量必须对应。");
            Names = names;
            Counts = counts;
            Dirty = true;
            selected = -1;
            SelectedIndex = selection;
        }

        public void ClearSelected() => SelectedIndex = -1;
    }

    public sealed class WebGalleryRows
    {
        internal GalleryRow[] Rows = Array.Empty<GalleryRow>();
        internal bool Dirty = true;
        internal bool SoftUpdate;
        internal int Generation;
        internal readonly HashSet<int> Pending = new HashSet<int>();
        private readonly Dictionary<(string, long), string> thumbnails = new Dictionary<(string, long), string>();
        private readonly Queue<(string, long)> order = new Queue<(string, long)>();
        private int selected = -1;
        public bool Enabled { get; set; } = true;
        public string DetailHeader { get; set; } = "照片时间";
        public int RowCount => Rows.Length;
        public int FirstVisibleIndex { get; private set; } = -1;
        public int LastVisibleIndex { get; private set; } = -1;
        public int[] VisibleIndices { get; private set; } = Array.Empty<int>();
        public int SelectedIndex
        {
            get => selected;
            set
            {
                if (value == selected || value < -1 || value >= Rows.Length) return;
                selected = value;
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public event EventHandler SelectedIndexChanged;
        public event EventHandler ItemActivated;

        public void SetRows(GalleryRow[] rows, bool preserveView = false)
        {
            Rows = rows;
            FirstVisibleIndex = LastVisibleIndex = -1;
            VisibleIndices = Array.Empty<int>();
            Generation++;
            Dirty = true;
            SoftUpdate = preserveView;
            Pending.Clear();
            SelectedIndex = -1;
        }

        internal void Activate(int index)
        {
            SelectedIndex = index;
            ItemActivated?.Invoke(this, EventArgs.Empty);
        }

        internal void SetViewport(int first, int last, int[] indices = null)
        {
            if (indices != null && indices.Length > 0)
            {
                var valid = new List<int>(Math.Min(indices.Length, 160));
                int min = int.MaxValue, max = -1;
                foreach (int idx in indices)
                {
                    if (idx < 0 || idx >= Rows.Length) continue;
                    valid.Add(idx);
                    if (idx < min) min = idx;
                    if (idx > max) max = idx;
                    if (HasThumbnail(idx)) Pending.Add(idx);
                    if (valid.Count >= 160) break;
                }
                if (valid.Count > 0)
                {
                    VisibleIndices = valid.ToArray();
                    FirstVisibleIndex = min;
                    LastVisibleIndex = max;
                }
                return;
            }
            if (first < 0 || last < first || last >= Rows.Length || last - first >= 300) return;
            VisibleIndices = Array.Empty<int>();
            FirstVisibleIndex = first;
            LastVisibleIndex = last;
            for (int index = first; index <= last; index++)
                if (HasThumbnail(index)) Pending.Add(index);
        }

        public bool HasThumbnail(int index) => thumbnails.ContainsKey(Rows[index].Key);
        internal string Thumbnail(int index) => thumbnails.TryGetValue(Rows[index].Key, out string data) ? data : null;

        public void SetThumbnail(int index, Bitmap bitmap)
        {
            using (bitmap)
            {
                var key = Rows[index].Key;
                string data = GalleryWebFrontend.EncodeThumbnail(bitmap);
                if (thumbnails.TryAdd(key, data)) order.Enqueue(key);
                else thumbnails[key] = data;
                while (order.Count > 384) thumbnails.Remove(order.Dequeue());
                Pending.Add(index);
            }
        }

        public void ClearThumbnails()
        {
            thumbnails.Clear();
            order.Clear();
            Pending.Clear();
        }
    }

    public sealed class GalleryWebFrontend : IDisposable
    {
        internal const string Origin = "https://phonehub.example/";
        private const string Page = Origin + "index.html";
        private readonly GalleryWindow window;
        private readonly WebView2 browser;
        private readonly string uiFolder, profileFolder;
        private Bitmap sentPreview;
        private string lastState, brand;
        private bool transparent;

        public WebGalleryLabel PathLabel { get; } = new WebGalleryLabel();
        public WebGalleryLabel PreviewHeading { get; } = new WebGalleryLabel { Text = "预览" };
        public WebGalleryLabel PreviewTitle { get; } = new WebGalleryLabel();
        public WebGalleryLabel Message { get; } = new WebGalleryLabel();
        public WebGalleryButton Bar { get; } = new WebGalleryButton();
        public WebGalleryButton Up { get; } = new WebGalleryButton();
        public WebGalleryButton Copy { get; } = new WebGalleryButton();
        public WebGalleryButton Open { get; } = new WebGalleryButton();
        public WebGalleryButton Save { get; } = new WebGalleryButton();
        public WebGalleryButton Upload { get; } = new WebGalleryButton();
        public WebGalleryButton FilesFolder { get; } = new WebGalleryButton();
        public WebGalleryButton Downloads { get; } = new WebGalleryButton();
        public bool PhotoView { get; set; } = true;
        public WebGalleryPreview Preview { get; } = new WebGalleryPreview();
        public WebGalleryAlbums Albums { get; } = new WebGalleryAlbums();
        public WebGalleryRows Entries { get; } = new WebGalleryRows();
        public bool Ready { get; private set; }
        public string Failure { get; private set; }
        public event EventHandler<WebGalleryCommand> Command;
        public event EventHandler PageReady;

        public GalleryWebFrontend(GalleryWindow window, string uiFolder, string profileFolder, Icon icon)
        {
            this.window = window;
            this.uiFolder = uiFolder;
            this.profileFolder = profileFolder;
            using Bitmap mark = icon.ToBitmap();
            brand = EncodeImage(mark);
            browser = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.Transparent,
                AllowExternalDrop = true
            };
            window.Controls.Add(browser);
        }

        public async Task InitializeAsync()
        {
            var options = new CoreWebView2EnvironmentOptions("--disable-background-networking --no-first-run");
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, profileFolder, options);
            if (window.IsDisposed) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (window.IsDisposed) return;
            CoreWebView2 core = browser.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            try { core.Settings.IsNonClientRegionSupportEnabled = true; }
            catch (NotImplementedException) { /* Older runtimes use the existing pointer handler. */ }
            core.SetVirtualHostNameToFolderMapping("phonehub.example", uiFolder, CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) Failure = "手机互通界面加载失败。";
            };
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                    e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Failure = "手机互通界面进程已退出。";
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                string uri = e.Request.Uri;
                if (uri.StartsWith(Origin, StringComparison.Ordinal) ||
                    uri.StartsWith("data:image/png;", StringComparison.Ordinal)) return;
                e.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            };
            core.WebMessageReceived += Receive;
            core.Navigate(Page);
        }

        private void Receive(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (e.Source != Page || e.WebMessageAsJson.Length > 65536) return;
            try
            {
                using JsonDocument document = JsonDocument.Parse(e.WebMessageAsJson);
                JsonElement data = document.RootElement;
                if (data.ValueKind != JsonValueKind.Object ||
                    !data.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String) return;
                string action = type.GetString();
                if (action == "ready")
                {
                    if (Ready) return;
                    Ready = true;
                    PageReady?.Invoke(this, EventArgs.Empty);
                    return;
                }
                if (!Ready || window.IsDisposed) return;
                switch (action)
                {
                    case "drag":
                        window.BeginNativeAction(2);
                        break;
                    case "resize":
                        if (ReadInt(data, "hit", out int hit) && hit >= 10 && hit <= 17 &&
                            window.WindowState != FormWindowState.Maximized) window.BeginNativeAction(hit);
                        break;
                    case "close":
                        window.BeginInvoke((Action)window.Close);
                        break;
                    case "minimize":
                        window.WindowState = FormWindowState.Minimized;
                        break;
                    case "maximize":
                        window.ToggleMaximized();
                        break;
                    case "viewport":
                        if (CurrentView(data))
                        {
                            int[] indices = ReadIntArray(data, "indices", 160);
                            if (indices != null && indices.Length > 0) Entries.SetViewport(0, 0, indices);
                            else if (ReadInt(data, "first", out int first) && ReadInt(data, "last", out int last))
                                Entries.SetViewport(first, last);
                        }
                        break;
                    case "select":
                    case "activate":
                        if (Entries.Enabled && CurrentView(data) && ReadInt(data, "index", out int index) &&
                            index >= 0 && index < Entries.RowCount)
                        {
                            if (action == "select") Entries.SelectedIndex = index;
                            else Entries.Activate(index);
                        }
                        break;
                    case "album":
                        if (Albums.Enabled && ReadInt(data, "index", out int album) && album >= 0)
                            Albums.SelectedIndex = album;
                        break;
                    case "all-files": if (FilesFolder.Enabled) Notify(action); break;
                    case "downloads": if (Downloads.Enabled) Notify(action); break;
                    case "refresh": if (Bar.Enabled) Notify(action); break;
                    case "parent": if (Up.Enabled && Up.Visible) Notify(action); break;
                    case "copy": if (Copy.Enabled && CurrentView(data)) Notify(action); break;
                    case "open": if (Open.Enabled && CurrentView(data)) Notify(action); break;
                    case "save": if (Save.Enabled && CurrentView(data)) Notify(action); break;
                    case "save-many":
                        if (Entries.Enabled && CurrentView(data))
                        {
                            int[] batch = ReadIntArray(data, "indices", 2000);
                            if (batch != null && batch.Length > 0) Notify(action, indices: batch);
                        }
                        break;
                    case "upload":
                        if (Upload.Enabled) Notify(action);
                        break;
                    case "drop-files":
                        if (Upload.Enabled && e.AdditionalObjects != null && e.AdditionalObjects.Count > 0)
                        {
                            var paths = new List<string>();
                            foreach (object obj in e.AdditionalObjects)
                            {
                                if (obj is CoreWebView2File file && !string.IsNullOrEmpty(file.Path) && File.Exists(file.Path))
                                    paths.Add(file.Path);
                            }
                            if (paths.Count > 0) Notify(action, filePaths: paths.ToArray());
                        }
                        break;
                }
            }
            catch (JsonException) {}
        }

        private void Notify(string action, int[] indices = null, string[] filePaths = null)
        {
            int generation = Entries.Generation;
            window.BeginInvoke((Action)(() =>
            {
                if (!window.IsDisposed && Failure == null && generation == Entries.Generation)
                    Command?.Invoke(this, new WebGalleryCommand(action, indices, filePaths));
            }));
        }
        private bool CurrentView(JsonElement data) => ReadInt(data, "generation", out int value) && value == Entries.Generation;

        private static bool ReadInt(JsonElement data, string field, out int number)
        {
            number = 0;
            return data.TryGetProperty(field, out JsonElement value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out number);
        }

        private static int[] ReadIntArray(JsonElement data, string field, int maxCount)
        {
            if (!data.TryGetProperty(field, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
                return null;
            var list = new List<int>();
            var seen = new HashSet<int>();
            foreach (JsonElement item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int val) && seen.Add(val))
                {
                    list.Add(val);
                    if (list.Count >= maxCount) break;
                }
            }
            return list.ToArray();
        }

        public void Flush()
        {
            if (!Ready || window.IsMovingOrSizing || Failure != null) return;
            if (brand != null)
            {
                Send(new { type = "brand", image = brand });
                brand = null;
            }
            if (Albums.Dirty)
            {
                Albums.Dirty = false;
                Send(new { type = "albums", names = Albums.Names, counts = Albums.Counts });
            }
            if (Entries.Dirty)
            {
                Entries.Dirty = false;
                bool soft = Entries.SoftUpdate;
                Entries.SoftUpdate = false;
                var rows = new string[Entries.Rows.Length][];
                for (int index = 0; index < rows.Length; index++)
                {
                    GalleryRow row = Entries.Rows[index];
                    rows[index] = new[] { row.Name, row.Detail, row.Directory ? "folder" : row.Photo ? "image" : "file" };
                }
                Send(new { type = "rows", generation = Entries.Generation, rows, soft });
            }
            if (Entries.Pending.Count != 0)
            {
                var images = new Dictionary<int, string>();
                foreach (int index in Entries.Pending)
                {
                    string data = Entries.Thumbnail(index);
                    if (data != null) images[index] = data;
                }
                Entries.Pending.Clear();
                if (images.Count > 0) Send(new { type = "thumbnails", generation = Entries.Generation, images });
            }
            if (!ReferenceEquals(sentPreview, Preview.Image))
            {
                sentPreview = Preview.Image;
                Send(new { type = "preview", generation = Entries.Generation, index = Entries.SelectedIndex,
                    image = sentPreview == null ? null : EncodeImage(sentPreview, 1100) });
            }
            bool acrylic = window.AcrylicEnabled;
            if (transparent != acrylic)
            {
                browser.DefaultBackgroundColor = acrylic ? Color.Transparent : GalleryTheme.Paper;
                transparent = acrylic;
            }
            string state = JsonSerializer.Serialize(new
            {
                type = "state", acrylic, title = PathLabel.Text, previewTitle = PreviewTitle.Text,
                previewHeading = PreviewHeading.Text, status = Message.Text, heading = Entries.DetailHeader,
                generation = Entries.Generation, selected = Entries.SelectedIndex, album = Albums.SelectedIndex,
                albumActive = Albums.HighlightSelection, albumsEnabled = Albums.Enabled, filesEnabled = Entries.Enabled,
                refreshEnabled = Bar.Enabled, parent = Up.Visible, parentEnabled = Up.Enabled,
                allowCopy = Copy.Enabled, allowOpen = Open.Enabled, allowSave = Save.Enabled,
                allowUpload = Upload.Enabled, photoView = PhotoView,
                rootCurrent = FilesFolder.Current, downloadCurrent = Downloads.Current,
                rootEnabled = FilesFolder.Enabled, downloadEnabled = Downloads.Enabled,
                maximized = window.WindowState == FormWindowState.Maximized
            });
            if (lastState == state) return;
            lastState = state;
            browser.CoreWebView2.PostWebMessageAsJson(state);
        }

        private void Send<T>(T message) => browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));

        public void SetMoving(bool active)
        {
            if (Ready && Failure == null) Send(new { type = "moving", active });
        }

        private static readonly ImageCodecInfo JpegCodec = Array.Find(
            ImageCodecInfo.GetImageEncoders(),
            codec => codec.FormatID == ImageFormat.Jpeg.Guid);

        internal static string EncodeThumbnail(Bitmap source)
        {
            using var stream = new MemoryStream();
            if (JpegCodec != null)
            {
                using var encoderParams = new EncoderParameters(1);
                encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
                source.Save(stream, JpegCodec, encoderParams);
                return "data:image/jpeg;base64," + Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
            }
            source.Save(stream, ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
        }

        internal static string EncodeImage(Bitmap source, int maximum = 0)
        {
            using var stream = new MemoryStream();
            int side = Math.Max(source.Width, source.Height);
            if (maximum == 0 || side <= maximum) source.Save(stream, ImageFormat.Png);
            else
            {
                double scale = (double)maximum / side;
                using var scaled = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)),
                    PixelFormat.Format32bppPArgb);
                using Graphics g = Graphics.FromImage(scaled);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(source, new Rectangle(Point.Empty, scaled.Size));
                scaled.Save(stream, ImageFormat.Png);
            }
            return "data:image/png;base64," + Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
        }

        public void Dispose() => browser.Dispose();
    }
}
