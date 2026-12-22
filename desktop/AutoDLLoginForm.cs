using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AutoDLMonitor
{
    internal sealed class AutoDLLoginForm : Form
    {
        internal const string LoginUrl = "https://www.autodl.com/login?url=%2Fmarket%2Flist";
        private const string Guidance = "请在页面内完成手机号或密码登录，登录成功后将自动返回。";
        private readonly string _browserDataFolder;
        private readonly MarketClient _validator;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly WebView2 _browser;
        private readonly Label _status;
        private readonly Button _reload;
        private readonly Button _market;
        private string _pendingAuthorization;
        private string _lastCheckedAuthorization;
        private bool _initializing;
        private bool _validating;
        private bool _closing;
        private bool _accepted;

        public string Authorization { get; private set; }

        public AutoDLLoginForm(string browserDataFolder, MarketClient validator = null)
        {
            _browserDataFolder = browserDataFolder;
            _validator = validator ?? new MarketClient();
            Text = "登录 AutoDL";
            Font = new Font("Microsoft YaHei UI", 10F);
            MinimumSize = new Size(820, 620);
            Rectangle workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(1400, Math.Max(800, workArea.Width - 70)),
                Math.Min(780, Math.Max(540, workArea.Height - 90)));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Icon = SystemIcons.Application;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            Controls.Add(layout);

            var toolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Padding = new Padding(12, 2, 10, 2),
                Margin = new Padding(0),
                BackColor = Color.FromArgb(22, 36, 54)
            };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
            toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var origin = new Label
            {
                Text = "AutoDL 官方登录 · www.autodl.com",
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _reload = new Button { Text = "重新打开登录页", Dock = DockStyle.Fill, Enabled = false };
            _market = new Button { Text = "进入算力市场", Dock = DockStyle.Fill, Enabled = false };
            toolbar.Controls.Add(origin, 0, 0);
            toolbar.Controls.Add(_reload, 1, 0);
            toolbar.Controls.Add(_market, 2, 0);
            layout.Controls.Add(toolbar, 0, 0);

            _browser = new WebView2 { Name = "autoDlBrowser", Dock = DockStyle.Fill, Margin = new Padding(0) };
            _browser.SizeChanged += delegate { FitBrowserWidth(); };
            layout.Controls.Add(_browser, 0, 1);

            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Padding = new Padding(12, 2, 8, 2),
                Margin = new Padding(0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _status = new Label
            {
                Name = "loginStatus",
                Text = "正在打开 AutoDL 登录页…",
                Dock = DockStyle.Fill,
                ForeColor = Color.FromArgb(29, 42, 59),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            var cancel = new Button { Text = "取消", Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
            CancelButton = cancel;
            footer.Controls.Add(_status, 0, 0);
            footer.Controls.Add(cancel, 1, 0);
            layout.Controls.Add(footer, 0, 2);

            _reload.Click += async delegate
            {
                if (_browser.CoreWebView2 == null)
                    await InitializeBrowserAsync();
                else
                    Navigate(LoginUrl);
            };
            _market.Click += delegate { Navigate(MarketClient.MarketUrl); };
            Shown += async delegate { await InitializeBrowserAsync(); };
        }

        private async Task InitializeBrowserAsync()
        {
            if (_closing || _initializing)
                return;

            _initializing = true;
            UpdateButtons();
            _status.Text = "正在打开 AutoDL 登录页…";
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, _browserDataFolder);
                if (_closing)
                    return;

                CoreWebView2ControllerOptions options = environment.CreateCoreWebView2ControllerOptions();
                options.ProfileName = "AutoDLLogin";
                options.IsInPrivateModeEnabled = true;
                await _browser.EnsureCoreWebView2Async(environment, options);
                if (_closing)
                    return;

                CoreWebView2 web = _browser.CoreWebView2;
                web.Profile.IsPasswordAutosaveEnabled = false;
                web.Profile.IsGeneralAutofillEnabled = false;
                web.Settings.IsWebMessageEnabled = false;
                web.Settings.AreDevToolsEnabled = false;
                web.NavigationStarting += NavigationStarting;
                web.NavigationCompleted += NavigationCompleted;
                web.NewWindowRequested += NewWindowRequested;
                web.WebResourceResponseReceived += WebResourceResponseReceived;
                FitBrowserWidth();
                Navigate(LoginUrl);
            }
            catch (Exception)
            {
                if (!_closing)
                    _status.Text = "登录页面初始化失败。请重试，或使用主窗口中的手动授权。";
            }
            finally
            {
                _initializing = false;
                if (!_closing)
                    UpdateButtons();
            }
        }

        private void FitBrowserWidth()
        {
            if (_closing || _browser.CoreWebView2 == null || _browser.ClientSize.Width <= 0)
                return;
            _browser.ZoomFactor = Math.Min(1.0, Math.Max(0.55, _browser.ClientSize.Width / 1440.0));
        }

        private void Navigate(string address)
        {
            if (_browser.CoreWebView2 == null)
                return;
            _lastCheckedAuthorization = null;
            _pendingAuthorization = null;
            _status.Text = Guidance;
            _browser.CoreWebView2.Navigate(address);
        }

        private void NavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!IsOfficialOrigin(e.Uri) && e.Uri != "about:blank")
            {
                e.Cancel = true;
                _status.Text = "请在 AutoDL 官方页面完成登录。";
            }
        }

        private void NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_closing || _validating)
                return;
            if (!e.IsSuccess)
                _status.Text = "登录页加载失败，请重新打开登录页。";
            else if (_lastCheckedAuthorization == null)
                _status.Text = Guidance;
        }

        private void NewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            if (IsOfficialOrigin(e.Uri))
                Navigate(e.Uri);
        }

        private async void WebResourceResponseReceived(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (_closing || _accepted)
                return;

            string candidate;
            try
            {
                if (!IsOfficialApi(e.Request.Uri) || e.Response.StatusCode < 200 || e.Response.StatusCode >= 300)
                    return;

                CoreWebView2HttpRequestHeaders headers = e.Request.Headers;
                if (!headers.Contains("Authorization"))
                    return;
                candidate = MarketClient.NormalizeAuthorization(headers.GetHeader("Authorization"));
            }
            catch (Exception)
            {
                return;
            }

            if (candidate == null || candidate == _lastCheckedAuthorization || candidate == _pendingAuthorization)
                return;

            // Inspect only the authorization header of the dedicated login browser's AutoDL API requests.
            // The credential is accepted after a successful, read-only market inventory request.
            _pendingAuthorization = candidate;
            if (!_validating)
                await ValidatePendingAsync();
        }

        private async Task ValidatePendingAsync()
        {
            _validating = true;
            UpdateButtons();
            try
            {
                while (!_closing && _pendingAuthorization != null)
                {
                    string candidate = _pendingAuthorization;
                    _pendingAuthorization = null;
                    _lastCheckedAuthorization = candidate;
                    _status.Text = "正在验证 AutoDL 登录状态…";
                    try
                    {
                        await _validator.ValidateAuthorizationAsync(candidate, _lifetime.Token);
                        if (_closing)
                            return;

                        Authorization = candidate;
                        _accepted = true;
                        _status.Text = "已登录，返回监控窗口…";
                        BeginInvoke(new Action(delegate
                        {
                            if (_closing)
                                return;
                            DialogResult = DialogResult.OK;
                            Close();
                        }));
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (MarketException ex)
                    {
                        if (_closing)
                            return;
                        _status.Text = ex.Failure == MarketFailure.Authorization
                            ? "请继续完成账号登录，登录后会自动验证。"
                            : ex.Message + "。可点击「进入算力市场」重新验证。";
                    }
                    catch (Exception)
                    {
                        if (!_closing)
                            _status.Text = "登录验证未完成，可点击「进入算力市场」再次验证。";
                    }
                }
            }
            finally
            {
                _validating = false;
                if (!_closing)
                    UpdateButtons();
            }
        }

        private void UpdateButtons()
        {
            _reload.Enabled = !_initializing && !_validating && !_accepted;
            _market.Enabled = _reload.Enabled && _browser.CoreWebView2 != null;
        }

        internal static bool IsOfficialOrigin(string address)
        {
            Uri uri;
            return Uri.TryCreate(address, UriKind.Absolute, out uri) &&
                uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
                (uri.Host.Equals("www.autodl.com", StringComparison.OrdinalIgnoreCase) ||
                    uri.Host.Equals("autodl.com", StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsOfficialApi(string address)
        {
            return IsOfficialOrigin(address) &&
                new Uri(address).AbsolutePath.StartsWith("/api/v1/", StringComparison.Ordinal);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _closing = true;
            _lifetime.Cancel();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _validator.Dispose();
            _lifetime.Dispose();
            base.OnFormClosed(e);
        }
    }

    internal sealed class ManualAuthorizationForm : Form
    {
        private readonly TextBox _input;
        public string Authorization { get; private set; }

        public ManualAuthorizationForm()
        {
            Text = "手动授权";
            Font = new Font("Microsoft YaHei UI", 10F);
            ClientSize = new Size(585, 180);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(14)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            Controls.Add(layout);

            layout.Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                Text = "在浏览器登录 AutoDL 后，按 F12 打开网络请求，刷新算力市场，复制已登录 API 请求中的 authorization 值并粘贴到下方。"
            }, 0, 0);
            _input = new TextBox
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 4),
                UseSystemPasswordChar = true
            };
            layout.Controls.Add(_input, 0, 1);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft
            };
            var ok = new Button { Text = "使用授权", Size = new Size(104, 32) };
            var cancel = new Button { Text = "取消", Size = new Size(86, 32), DialogResult = DialogResult.Cancel };
            AcceptButton = ok;
            CancelButton = cancel;
            ok.Click += delegate
            {
                Authorization = MarketClient.NormalizeAuthorization(_input.Text);
                if (Authorization == null)
                {
                    _input.Focus();
                    return;
                }
                DialogResult = DialogResult.OK;
                Close();
            };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            layout.Controls.Add(buttons, 0, 2);
        }
    }
}
