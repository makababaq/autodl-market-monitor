using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AutoDLMonitor
{
    internal sealed class MachineOffersForm : Form
    {
        private readonly DataGridView _grid;
        public MachineOffer SelectedOffer { get; private set; }

        public MachineOffersForm(string regionName, string model, IEnumerable<MachineOffer> offers)
        {
            Text = regionName + " / " + model + " 可租主机";
            Font = new Font("Microsoft YaHei UI", 10F);
            ClientSize = new Size(920, 505);
            MinimumSize = new Size(820, 380);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(14)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            Controls.Add(layout);
            layout.Controls.Add(new Label
            {
                Text = regionName + "  ·  " + model + "  ·  按量单价（元/时）",
                Font = new Font(Font, FontStyle.Bold),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            }, 0, 0);

            _grid = new DataGridView
            {
                Name = "machineOffers",
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                EnableHeadersVisualStyles = false,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal
            };
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(226, 234, 242);
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(207, 232, 225);
            _grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(29, 42, 59);
            _grid.RowTemplate.Height = 32;
            AddColumn("主机", 18);
            AddColumn("主机 ID", 24);
            AddColumn("空闲", 9);
            AddColumn("总量", 9);
            AddColumn("可扩容（GB）", 16);
            AddColumn("单价", 13);
            _grid.Columns.Add(new DataGridViewLinkColumn
            {
                HeaderText = "租用",
                FillWeight = 11,
                LinkColor = Color.FromArgb(4, 116, 91),
                TrackVisitedState = false
            });
            foreach (MachineOffer offer in offers)
            {
                string range = !offer.MaxExpansionGb.HasValue ? "待确认" :
                    offer.MaxExpansionGb.Value == 0 ? "不可扩容" : "0–" + offer.MaxExpansionGb.Value;
                int index = _grid.Rows.Add(offer.DisplayName, offer.MachineId, offer.Idle, offer.Total,
                    range, MachineOffer.FormatPrice(offer.PricePerHour), "去租用");
                _grid.Rows[index].Tag = offer;
            }
            layout.Controls.Add(_grid, 0, 1);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var close = new Button { Text = "关闭", Size = new Size(82, 34), DialogResult = DialogResult.Cancel };
            var rent = new Button { Text = "租用所选主机", Size = new Size(130, 34) };
            buttons.Controls.Add(close);
            buttons.Controls.Add(rent);
            layout.Controls.Add(buttons, 0, 2);
            CancelButton = close;
            rent.Click += delegate { SelectOffer(_grid.CurrentRow); };
            _grid.CellContentClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == _grid.Columns.Count - 1)
                    SelectOffer(_grid.Rows[e.RowIndex]);
            };
        }

        private void AddColumn(string title, float weight)
        {
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                FillWeight = weight,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }

        private void SelectOffer(DataGridViewRow row)
        {
            if (row == null)
                return;
            SelectedOffer = row.Tag as MachineOffer;
            if (SelectedOffer != null)
            {
                DialogResult = DialogResult.OK;
                Close();
            }
        }
    }

    internal sealed class RentalPageForm : Form
    {
        private sealed class PresetResult
        {
            public string Status { get; set; }
            public int? ExpansionGb { get; set; }
            public int? MinGb { get; set; }
            public int? MaxGb { get; set; }
        }

        private const string PresetStatus = "window.__autoDlRentalPreset";
        private readonly MachineOffer _offer;
        private readonly string _rentalPath;
        private readonly string _authorization;
        private readonly string _browserDataFolder;
        private readonly RentalPreset _preset;
        private readonly WebView2 _browser;
        private readonly Label _status;
        private readonly Button _reload;
        private string _bootstrapId;
        private ulong _navigationId;
        private bool _closing;
        private bool _initializing;

        public RentalPageForm(MachineOffer offer, string regionName, string authorization, string browserDataFolder,
            RentalPreset preset)
        {
            _offer = offer;
            _preset = preset;
            _rentalPath = new Uri(offer.RentalUrl).AbsolutePath;
            _authorization = authorization;
            _browserDataFolder = browserDataFolder;
            Text = "AutoDL 租用 · " + offer.Model;
            Font = new Font("Microsoft YaHei UI", 10F);
            MinimumSize = new Size(820, 620);
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(1470, Math.Max(800, area.Width - 70)),
                Math.Min(860, Math.Max(540, area.Height - 90)));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            Controls.Add(layout);

            var toolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Color.FromArgb(22, 36, 54),
                Padding = new Padding(12, 3, 8, 3),
                Margin = new Padding(0)
            };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            string quote = offer.PricePerHour.HasValue
                ? " · ¥" + MachineOffer.FormatPrice(offer.PricePerHour) + "/时"
                : "";
            toolbar.Controls.Add(new Label
            {
                Text = offer.Model + " · " + regionName + " / " + offer.DisplayName + quote,
                ForeColor = Color.White,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            }, 0, 0);
            _reload = new Button { Text = "重新加载", Dock = DockStyle.Fill, Enabled = false };
            var external = new Button { Text = "在浏览器打开", Dock = DockStyle.Fill };
            toolbar.Controls.Add(_reload, 1, 0);
            toolbar.Controls.Add(external, 2, 0);
            layout.Controls.Add(toolbar, 0, 0);

            _browser = new WebView2 { Name = "rentalBrowser", Dock = DockStyle.Fill, Margin = new Padding(0) };
            _browser.SizeChanged += delegate { FitBrowserWidth(); };
            layout.Controls.Add(_browser, 0, 1);
            _status = new Label
            {
                Name = "rentalStatus",
                Text = "正在打开 AutoDL 官方租用页面…",
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                Padding = new Padding(10, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft
            };
            layout.Controls.Add(_status, 0, 2);

            _reload.Click += async delegate
            {
                if (_browser.CoreWebView2 == null)
                    await InitializeAsync();
                else
                    _browser.CoreWebView2.Navigate(_offer.RentalUrl);
            };
            external.Click += delegate { OpenExternal(_offer.RentalUrl); };
            Shown += async delegate { await InitializeAsync(); };
        }

        private async Task InitializeAsync()
        {
            if (_initializing || _closing)
                return;
            _initializing = true;
            _reload.Enabled = false;
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, _browserDataFolder);
                if (_closing)
                    return;
                var options = environment.CreateCoreWebView2ControllerOptions();
                options.ProfileName = "AutoDLRental";
                options.IsInPrivateModeEnabled = true;
                await _browser.EnsureCoreWebView2Async(environment, options);
                if (_closing)
                    return;

                CoreWebView2 web = _browser.CoreWebView2;
                web.Profile.IsPasswordAutosaveEnabled = false;
                web.Profile.IsGeneralAutofillEnabled = false;
                web.Settings.IsWebMessageEnabled = false;
                web.Settings.AreDevToolsEnabled = false;
                web.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e)
                {
                    if (!AutoDLLoginForm.IsOfficialOrigin(e.Uri) && e.Uri != "about:blank")
                        e.Cancel = true;
                    else
                        _navigationId = e.NavigationId;
                };
                web.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e)
                {
                    e.Handled = true;
                    if (AutoDLLoginForm.IsOfficialOrigin(e.Uri))
                        web.Navigate(e.Uri);
                };
                web.NavigationCompleted += NavigationCompleted;

                if (!String.IsNullOrEmpty(_authorization))
                    _bootstrapId = await web.AddScriptToExecuteOnDocumentCreatedAsync(SessionBootstrap(_authorization));
                if (_closing)
                    return;

                FitBrowserWidth();
                web.Navigate(_offer.RentalUrl);
            }
            catch (Exception)
            {
                if (!_closing)
                    _status.Text = "租用页暂时无法打开，可使用上方浏览器入口。";
            }
            finally
            {
                _initializing = false;
                if (!_closing)
                    _reload.Enabled = true;
            }
        }

        private async void NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_closing || _navigationId != e.NavigationId)
                return;
            CoreWebView2 web = _browser.CoreWebView2;
            if (_bootstrapId != null && AutoDLLoginForm.IsOfficialOrigin(web.Source))
            {
                web.RemoveScriptToExecuteOnDocumentCreated(_bootstrapId);
                _bootstrapId = null;
            }
            if (!e.IsSuccess)
            {
                _status.Text = "租用页加载失败，请重新加载或在浏览器打开。";
                return;
            }
            if (!IsRentalPage(web.Source))
            {
                _status.Text = "请在 AutoDL 页面核对实时价格、主机与镜像后确认租用。";
                return;
            }

            _status.Text = "正在预选 " + _preset.Description() + "…";
            PresetResult result = null;
            try
            {
                string script;
                using (var stream = typeof(RentalPageForm).Assembly.GetManifestResourceStream("AutoDLMonitor.RentalPreset.js"))
                using (var reader = new StreamReader(stream))
                    script = reader.ReadToEnd();
                var json = new JavaScriptSerializer();
                result = json.Deserialize<PresetResult>(await web.ExecuteScriptAsync(script + "(" +
                    json.Serialize(_rentalPath) + "," + json.Serialize(_preset.Data) + ")"));
                for (int i = 0; i < 80 && result != null && result.Status == "pending"; i++)
                {
                    await Task.Delay(200);
                    if (_closing || _navigationId != e.NavigationId || !IsRentalPage(web.Source))
                        return;
                    result = json.Deserialize<PresetResult>(await web.ExecuteScriptAsync(PresetStatus));
                }
            }
            catch (Exception)
            {
                result = null;
            }
            if (_closing || _navigationId != e.NavigationId)
                return;
            switch (result == null ? null : result.Status)
            {
                case "applied":
                    _status.Text = "已预选 " + _preset.Description(result.ExpansionGb) + "。请核对后确认租用。";
                    break;
                case "unavailable":
                    _status.Text = "此主机暂无指定镜像，请手动选择镜像并核对扩容设置。";
                    break;
                case "diskUnavailable":
                    _status.Text = result.MinGb.HasValue && result.MaxGb.HasValue
                        ? "此主机的扩容范围为 " + result.MinGb + "–" + result.MaxGb + " GB。目标低于下限，请手动选择。"
                        : "无法自动设置扩容，请在租用页核对可扩容范围和费用。";
                    break;
                default:
                    _status.Text = "请手动核对镜像、CUDA 版本和扩容设置。";
                    break;
            }
        }

        private bool IsRentalPage(string address)
        {
            Uri uri;
            return AutoDLLoginForm.IsOfficialOrigin(address) && Uri.TryCreate(address, UriKind.Absolute, out uri) &&
                uri.AbsolutePath.TrimEnd('/') == _rentalPath;
        }

        internal static string SessionBootstrap(string authorization)
        {
            // Restore the user's own AutoDL session only inside the official top-level origin.
            // The website still controls the checkout and all order confirmation.
            string token = new JavaScriptSerializer().Serialize(authorization);
            return "if(window.top===window&&(location.origin==='https://www.autodl.com'||" +
                "location.origin==='https://autodl.com')){localStorage.setItem('token'," + token + ");}";
        }

        private void FitBrowserWidth()
        {
            if (_closing || _browser.CoreWebView2 == null || _browser.ClientSize.Width <= 0)
                return;
            _browser.ZoomFactor = Math.Min(1.0, Math.Max(0.55, _browser.ClientSize.Width / 1440.0));
        }

        private void OpenExternal(string address)
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            }
            catch (Exception)
            {
                _status.Text = "浏览器打开失败，请使用内嵌租用页面。";
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _closing = true;
            base.OnFormClosing(e);
        }
    }
}
