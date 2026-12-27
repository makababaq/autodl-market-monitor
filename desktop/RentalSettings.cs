using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AutoDLMonitor
{
    internal sealed class RentalPreset
    {
        public static readonly RentalPreset Default = new RentalPreset(
            new[] { "Miniconda", "conda3", "Ubuntu 22.04", "11.8" }, 0);

        private readonly string[] _image;
        private readonly int _expansionGb;

        private RentalPreset(string[] image, int expansionGb)
        {
            _image = image;
            _expansionGb = expansionGb;
        }

        public object Data { get { return new { image = _image, expansionGb = _expansionGb }; } }

        public string Description(int? actualGb = null)
        {
            string name = _image[0] == "Miniconda" && _image[1] == "conda3"
                ? "Miniconda3" : _image[0] + " " + _image[1];
            string cuda = _image[3].StartsWith("CUDA", StringComparison.OrdinalIgnoreCase)
                ? _image[3] : "CUDA " + _image[3];
            int size = actualGb ?? _expansionGb;
            string disk = size == 0 ? "不扩容" : "扩容 " + size + " GB";
            if (size < _expansionGb)
                disk += "（主机上限 " + size + " GB，目标 " + _expansionGb + " GB）";
            return name + " · " + _image[2] + " · " + cuda + " · " + disk;
        }

        public static RentalPreset Parse(object value)
        {
            var data = value as Dictionary<string, object>;
            object image, size;
            if (data == null || !data.TryGetValue("image", out image) ||
                !data.TryGetValue("expansionGb", out size) || !(size is int) || (int)size < 0)
                return null;
            var parts = image as object[];
            if (parts == null || parts.Length != 4)
                return null;
            var labels = parts.Select(part => (part as string ?? "").Trim()).ToArray();
            if (labels.Any(label => label.Length == 0 || label.Length > 64 ||
                label.Contains("/") || label.Any(Char.IsControl)))
                return null;
            return new RentalPreset(labels, (int)size);
        }
    }

    internal sealed class RentalPresetStore
    {
        private readonly string _file;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 4096 };

        public RentalPresetStore(string folder)
        {
            _file = Path.Combine(folder, "rental-settings.json");
        }

        public RentalPreset Load()
        {
            try
            {
                if (File.Exists(_file))
                    return RentalPreset.Parse(_json.DeserializeObject(File.ReadAllText(_file))) ?? RentalPreset.Default;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return RentalPreset.Default;
        }

        public bool Save(RentalPreset preset)
        {
            if (preset == null)
                return false;
            string temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file));
                File.WriteAllText(temp, _json.Serialize(preset.Data));
                if (File.Exists(_file))
                    File.Replace(temp, _file, null);
                else
                    File.Move(temp, _file);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal sealed class RentalSettingsForm : Form
    {
        private readonly RentalPresetStore _store;
        private readonly MarketClient _client;
        private readonly string _authorization;
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        private readonly WebView2 _browser = new WebView2 { Name = "settingsBrowser", Dock = DockStyle.Fill };

        public RentalSettingsForm(RentalPresetStore store, MarketClient client, string authorization, string browserDataFolder)
        {
            _store = store;
            _client = client;
            _authorization = authorization;
            Text = "租用环境";
            Font = new Font("Microsoft YaHei UI", 10F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(520, 540);
            MinimumSize = new Size(380, 380);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Controls.Add(_browser);
            Shown += async delegate
            {
                try
                {
                    var environment = await CoreWebView2Environment.CreateAsync(null, browserDataFolder);
                    if (_cancel.IsCancellationRequested)
                        return;
                    var options = environment.CreateCoreWebView2ControllerOptions();
                    options.ProfileName = "AutoDLSettings";
                    options.IsInPrivateModeEnabled = true;
                    await _browser.EnsureCoreWebView2Async(environment, options);
                    if (_cancel.IsCancellationRequested)
                        return;

                    // Only the embedded settings document can exchange messages with the application.
                    var web = _browser.CoreWebView2;
                    web.Settings.AreDevToolsEnabled = false;
                    bool initialNavigation = true;
                    web.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e)
                    {
                        e.Cancel = !initialNavigation || (e.Uri != "about:blank" &&
                            !e.Uri.StartsWith("data:text/html;charset=utf-8;base64,", StringComparison.Ordinal));
                        initialNavigation = false;
                    };
                    web.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e)
                    {
                        e.Handled = true;
                    };
                    web.WebMessageReceived += ReceiveMessage;
                    using (var stream = typeof(RentalSettingsForm).Assembly.GetManifestResourceStream("AutoDLMonitor.RentalSettings.html"))
                    using (var reader = new StreamReader(stream))
                        web.NavigateToString(reader.ReadToEnd());
                }
                catch (Exception)
                {
                    if (_cancel.IsCancellationRequested)
                        return;
                    MessageBox.Show(this, "无法打开租用环境设置，请检查 WebView2 运行时。", Text);
                    Close();
                }
            };
        }

        private async void ReceiveMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_cancel.IsCancellationRequested || e.Source != "about:blank")
                return;
            var message = _json.DeserializeObject(e.WebMessageAsJson) as Dictionary<string, object>;
            object type;
            if (message == null || !message.TryGetValue("type", out type))
                return;
            if (Equals(type, "close"))
                Close();
            else if (Equals(type, "save"))
            {
                object value;
                if (message.TryGetValue("preset", out value) && _store.Save(RentalPreset.Parse(value)))
                    Close();
                else
                    Send(new { type = "error" });
            }
            else if (Equals(type, "load"))
            {
                bool loading = !String.IsNullOrEmpty(_authorization);
                Send(new { type = "init", preset = _store.Load().Data, defaults = RentalPreset.Default.Data, loading });
                if (!loading)
                    return;
                object images = null;
                try { images = await _client.GetRentalImagesAsync(_authorization, _cancel.Token); }
                catch (MarketException) { }
                catch (OperationCanceledException) { return; }
                if (!_cancel.IsCancellationRequested)
                    Send(new { type = "catalog", images });
            }
        }

        private void Send(object message)
        {
            _browser.CoreWebView2.PostWebMessageAsJson(_json.Serialize(message));
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _cancel.Cancel();
            _cancel.Dispose();
            base.OnFormClosed(e);
        }
    }
}
