using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AutoDLMonitor
{
    internal sealed class MonitorForm : Form
    {
        private static readonly Color Background = Color.FromArgb(243, 246, 249);
        private static readonly Color Ink = Color.FromArgb(29, 42, 59);
        private static readonly Color Muted = Color.FromArgb(91, 109, 129);
        private static readonly Color Navy = Color.FromArgb(22, 36, 54);
        private static readonly Color Green = Color.FromArgb(4, 116, 91);
        private static readonly Color GreenTint = Color.FromArgb(227, 248, 238);
        private static readonly Color GoldTint = Color.FromArgb(255, 244, 218);
        private static readonly Color GoldInk = Color.FromArgb(139, 84, 15);
        private static readonly Color BlueTint = Color.FromArgb(232, 239, 247);

        private readonly MarketClient _client;
        private readonly LoginSessionStore _sessionStore;
        private readonly RentalPresetStore _rentalSettings;
        private readonly Func<IWin32Window, string> _loginDialog;
        private readonly Action<MachineOffer, string> _rentalPage;
        private readonly MonitorState _state = new MonitorState();
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly MarketRegion _allRegions = new MarketRegion("", "全部地区");

        private Label _accountStatus;
        private Label _loginHint;
        private Button _loginButton;
        private Button _logoutButton;
        private CheckBox _rememberLogin;
        private LinkLabel _manualAuthorization;
        private NumericUpDown _interval;
        private Button _startStop;
        private Button _refresh;
        private ComboBox _model;
        private ComboBox _region;
        private CheckBox _onlyAvailable;
        private NumericUpDown _maxPrice;
        private CheckBox _sortByPrice;
        private Button _viewMachines;
        private TableLayoutPanel _banner;
        private Label _headline;
        private Label _detail;
        private DataGridView _grid;
        private ListBox _events;
        private Label _status;
        private Label _updated;
        private Label _next;

        private MarketCatalog _catalog;
        private DateTime _catalogTime;
        private CancellationTokenSource _pollCancellation;
        private bool _running;
        private bool _busy;
        private bool _closing;
        private bool _updatingFilters;
        private string _authorization;
        private bool _authorizationVerified;
        private bool _sessionSaved;
        private bool _loginExpired;
        private string _sessionMessage;
        private DateTime _nextPoll = DateTime.MaxValue;
        private string _statusText = "等待开始";
        private string _problem;

        public MonitorForm(MarketClient client)
            : this(client, new LoginSessionStore(), null)
        {
        }

        internal MonitorForm(MarketClient client, LoginSessionStore sessionStore,
            Func<IWin32Window, string> loginDialog, Action<MachineOffer, string> rentalPage = null)
        {
            _client = client;
            _sessionStore = sessionStore;
            _rentalSettings = new RentalPresetStore(sessionStore.DataFolder);
            _loginDialog = loginDialog ?? ShowOfficialLogin;
            _rentalPage = rentalPage ?? ShowRentalPage;
            Text = "AutoDL 算力监控";
            Font = new Font("Microsoft YaHei UI", 10F);
            ForeColor = Ink;
            BackColor = Background;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1140, 780);
            MinimumSize = new Size(1000, 700);
            Icon = SystemIcons.Application;

            BuildLayout();

            _authorization = _sessionStore.Load();
            _sessionSaved = _authorization != null;
            if (_sessionSaved)
                _statusText = "已恢复登录，等待开始";

            _startStop.Click += StartStopClicked;
            _refresh.Click += RefreshClicked;
            _loginButton.Click += delegate { PromptLogin(); };
            _logoutButton.Click += delegate { Logout(); };
            _rememberLogin.CheckedChanged += RememberLoginChanged;
            _manualAuthorization.LinkClicked += delegate { PromptManualAuthorization(); };
            _model.TextChanged += FiltersChanged;
            _model.SelectedIndexChanged += FiltersChanged;
            _region.SelectedIndexChanged += FiltersChanged;
            _onlyAvailable.CheckedChanged += FiltersChanged;
            _maxPrice.ValueChanged += FiltersChanged;
            _sortByPrice.CheckedChanged += FiltersChanged;
            _viewMachines.Click += delegate { ViewMachineDetails(); };

            _timer.Interval = 1000;
            _timer.Tick += TimerTick;
            _timer.Start();
            RefreshView();
        }

        private void BuildLayout()
        {
            var shell = CreateLayout(1, 2);
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(shell);
            shell.Controls.Add(BuildHeader(), 0, 0);

            var content = CreateLayout(1, 6);
            content.Padding = new Padding(20, 16, 20, 10);
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            shell.Controls.Add(content, 0, 1);
            content.Controls.Add(BuildAuthorizationCard(), 0, 0);
            content.Controls.Add(BuildBanner(), 0, 1);
            content.Controls.Add(BuildFilters(), 0, 2);
            content.Controls.Add(BuildGrid(), 0, 3);
            content.Controls.Add(BuildEvents(), 0, 4);
            content.Controls.Add(BuildFooter(), 0, 5);
        }

        private Control BuildHeader()
        {
            var header = CreateLayout(3, 2);
            header.BackColor = Navy;
            header.Padding = new Padding(22, 10, 22, 10);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 35));

            var title = TextLabel("AutoDL 算力监控", 19, Color.White, true);
            var subtitle = TextLabel(_rentalSettings.Load().Description(), 10, Color.FromArgb(179, 196, 214));
            subtitle.Name = "rentalSummary";
            var settings = MakeButton("租用环境", Color.FromArgb(44, 64, 85), Color.White);
            settings.Name = "rentalSettings";
            settings.Margin = new Padding(4, 7, 6, 7);
            settings.Click += delegate
            {
                using (var dialog = new RentalSettingsForm(_rentalSettings, _client, _authorization,
                    _sessionStore.BrowserDataFolder))
                    dialog.ShowDialog(this);
                subtitle.Text = _rentalSettings.Load().Description();
            };
            var open = MakeButton("打开算力市场", Color.FromArgb(44, 64, 85), Color.White);
            open.Margin = new Padding(4, 7, 0, 7);
            open.Click += delegate { OpenMarket(); };
            header.Controls.Add(title, 0, 0);
            header.Controls.Add(subtitle, 0, 1);
            header.Controls.Add(settings, 1, 0);
            header.SetRowSpan(settings, 2);
            header.Controls.Add(open, 2, 0);
            header.SetRowSpan(open, 2);
            return header;
        }

        private Control BuildAuthorizationCard()
        {
            var card = CreateLayout(8, 2);
            card.BackColor = Color.White;
            card.Margin = new Padding(0, 0, 0, 10);
            card.Padding = new Padding(12, 6, 12, 4);
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 73));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _accountStatus = TextLabel("未登录", 10, Muted, true);
            _accountStatus.Name = "accountStatus";
            _loginButton = MakeButton("登录 AutoDL", BlueTint, Ink);
            _loginButton.Name = "login";
            _logoutButton = MakeButton("退出登录", BlueTint, Ink);
            _logoutButton.Name = "logout";
            _interval = new NumericUpDown
            {
                Name = "intervalSeconds",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 7, 7, 5),
                Minimum = 15,
                Maximum = 600,
                Value = 30,
                Increment = 15,
                TextAlign = HorizontalAlignment.Center
            };
            _refresh = MakeButton("立即刷新", BlueTint, Ink);
            _refresh.Name = "refresh";
            _startStop = MakeButton("开始监控", Green, Color.White);
            _startStop.Name = "startStop";

            card.Controls.Add(TextLabel("账号状态", 10, Ink, true), 0, 0);
            card.Controls.Add(_accountStatus, 1, 0);
            card.Controls.Add(_loginButton, 2, 0);
            card.Controls.Add(_logoutButton, 3, 0);
            card.Controls.Add(TextLabel("间隔（秒）", 9, Muted), 4, 0);
            card.Controls.Add(_interval, 5, 0);
            card.Controls.Add(_refresh, 6, 0);
            card.Controls.Add(_startStop, 7, 0);

            var accountHelp = CreateLayout(3, 1);
            accountHelp.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            accountHelp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            accountHelp.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 91));
            accountHelp.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _rememberLogin = new CheckBox
            {
                Name = "rememberLogin",
                Text = "记住登录",
                Checked = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0)
            };
            _loginHint = TextLabel("", 9, Muted);
            _manualAuthorization = new LinkLabel
            {
                Text = "手动授权",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                Margin = new Padding(0, 0, 4, 0),
                LinkColor = Green
            };
            accountHelp.Controls.Add(_rememberLogin, 0, 0);
            accountHelp.Controls.Add(_loginHint, 1, 0);
            accountHelp.Controls.Add(_manualAuthorization, 2, 0);
            card.Controls.Add(accountHelp, 0, 1);
            card.SetColumnSpan(accountHelp, 8);
            return card;
        }

        private Control BuildBanner()
        {
            _banner = CreateLayout(1, 2);
            _banner.Margin = new Padding(0, 0, 0, 10);
            _banner.Padding = new Padding(14, 6, 14, 7);
            _banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _banner.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            _banner.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
            _headline = TextLabel("", 18, Ink, true);
            _headline.Name = "availabilityHeadline";
            _detail = TextLabel("", 10, Muted);
            _banner.Controls.Add(_headline, 0, 0);
            _banner.Controls.Add(_detail, 0, 1);
            return _banner;
        }

        private Control BuildFilters()
        {
            var container = CreateLayout(1, 2);
            container.Margin = new Padding(0, 0, 0, 7);
            container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            container.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            container.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var filters = CreateLayout(6, 1);
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 75));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 147));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
            filters.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _model = new ComboBox
            {
                Name = "modelFilter",
                DropDownStyle = ComboBoxStyle.DropDown,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 7, 8, 5),
                MaxDropDownItems = 12
            };
            AddModelFilterOptions();
            _model.SelectedIndex = 0;
            _region = new ComboBox
            {
                Name = "regionFilter",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 7, 8, 5)
            };
            _region.Items.Add(_allRegions);
            _region.SelectedIndex = 0;
            _onlyAvailable = new CheckBox
            {
                Name = "onlyAvailable",
                Text = "仅看可租",
                Dock = DockStyle.Fill,
                Margin = new Padding(8, 0, 0, 0)
            };
            filters.Controls.Add(TextLabel("算力型号", 10, Ink, true), 0, 0);
            filters.Controls.Add(_model, 1, 0);
            filters.Controls.Add(TextLabel("可输入 CPU,4090", 9, Muted), 2, 0);
            filters.Controls.Add(TextLabel("地区", 10, Ink, true), 3, 0);
            filters.Controls.Add(_region, 4, 0);
            filters.Controls.Add(_onlyAvailable, 5, 0);
            container.Controls.Add(filters, 0, 0);

            var pricing = CreateLayout(6, 1);
            pricing.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            pricing.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            pricing.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            pricing.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            pricing.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pricing.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
            pricing.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _maxPrice = new NumericUpDown
            {
                Name = "maxHourlyPrice",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 7, 8, 5),
                DecimalPlaces = 3,
                Minimum = 0,
                Maximum = 10000,
                Increment = 0.1m,
                TextAlign = HorizontalAlignment.Center
            };
            _sortByPrice = new CheckBox
            {
                Name = "sortByPrice",
                Text = "低价优先",
                Dock = DockStyle.Fill,
                Margin = new Padding(5, 0, 0, 0)
            };
            _viewMachines = MakeButton("主机明细", BlueTint, Ink);
            _viewMachines.Name = "viewMachines";
            _viewMachines.Enabled = false;
            pricing.Controls.Add(TextLabel("最高单价", 10, Ink, true), 0, 0);
            pricing.Controls.Add(_maxPrice, 1, 0);
            pricing.Controls.Add(TextLabel("元/时 · 0 为不限", 9, Muted), 2, 0);
            pricing.Controls.Add(_sortByPrice, 3, 0);
            pricing.Controls.Add(TextLabel("按量计费 · 每个算力单元", 9, Muted), 4, 0);
            pricing.Controls.Add(_viewMachines, 5, 0);
            container.Controls.Add(pricing, 0, 1);
            return container;
        }

        private Control BuildGrid()
        {
            _grid = new StockGrid
            {
                Name = "stockGrid",
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                GridColor = Color.FromArgb(232, 237, 243),
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ReadOnly = true,
                RowHeadersVisible = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                EnableHeadersVisualStyles = false,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = 38
            };
            _grid.RowTemplate.Height = 32;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(226, 234, 242);
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
            _grid.DefaultCellStyle.Padding = new Padding(8, 0, 4, 0);
            _grid.DefaultCellStyle.ForeColor = Ink;
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(207, 232, 225);
            _grid.DefaultCellStyle.SelectionForeColor = Ink;

            AddColumn("算力型号", 20, 140, false);
            AddColumn("地区", 16, 106, false);
            AddColumn("显存", 9, 70, true);
            AddColumn("空闲", 10, 76, true);
            AddColumn("总量", 8, 60, true);
            AddColumn("最低价(元/时)", 12, 114, true);
            AddColumn("状态", 11, 90, true);
            AddColumn("更新时间", 12, 100, true);
            _grid.Columns.Add(new DataGridViewLinkColumn
            {
                Name = "rentLink",
                HeaderText = "租用",
                MinimumWidth = 76,
                FillWeight = 10,
                LinkColor = Green,
                TrackVisitedState = false,
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    Alignment = DataGridViewContentAlignment.MiddleCenter
                }
            });
            _grid.SelectionChanged += delegate { UpdateMachineButton(); };
            _grid.CellContentClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == _grid.Columns["rentLink"].Index)
                    RentRow(_grid.Rows[e.RowIndex].Tag as StockRow);
            };
            _grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0 && e.ColumnIndex != _grid.Columns["rentLink"].Index)
                    ViewMachineDetails();
            };
            return _grid;
        }

        private void AddColumn(string title, float weight, int minimumWidth, bool centered)
        {
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                FillWeight = weight,
                MinimumWidth = minimumWidth,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            if (centered)
            {
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }
            _grid.Columns.Add(column);
        }

        private Control BuildEvents()
        {
            var panel = CreateLayout(1, 2);
            panel.BackColor = Color.White;
            panel.Margin = new Padding(0, 10, 0, 0);
            panel.Padding = new Padding(12, 4, 12, 4);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.Controls.Add(TextLabel("可租记录（当前筛选）", 10, Ink, true), 0, 0);
            _events = new ListBox
            {
                Name = "stockEvents",
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                ForeColor = Muted,
                Margin = new Padding(0),
                HorizontalScrollbar = true,
                IntegralHeight = false,
                SelectionMode = System.Windows.Forms.SelectionMode.None
            };
            panel.Controls.Add(_events, 0, 1);
            return panel;
        }

        private Control BuildFooter()
        {
            var footer = CreateLayout(3, 1);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 181));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _status = TextLabel("", 9, Muted);
            _status.Name = "monitorStatus";
            _updated = TextLabel("", 9, Muted);
            _updated.TextAlign = ContentAlignment.MiddleRight;
            _next = TextLabel("", 9, Green);
            _next.TextAlign = ContentAlignment.MiddleRight;
            footer.Controls.Add(_status, 0, 0);
            footer.Controls.Add(_updated, 1, 0);
            footer.Controls.Add(_next, 2, 0);
            return footer;
        }

        private static TableLayoutPanel CreateLayout(int columns, int rows)
        {
            return new TableLayoutPanel
            {
                ColumnCount = columns,
                RowCount = rows,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                GrowStyle = TableLayoutPanelGrowStyle.FixedSize
            };
        }

        private Label TextLabel(string text, float size, Color color, bool bold = false)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = color,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private static Button MakeButton(string text, Color background, Color foreground)
        {
            var button = new Button
            {
                Text = text,
                Dock = DockStyle.Fill,
                Margin = new Padding(2, 4, 4, 4),
                FlatStyle = FlatStyle.Flat,
                BackColor = background,
                ForeColor = foreground,
                UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand,
                TabStop = true
            };
            button.FlatAppearance.BorderSize = 0;
            return button;
        }

        private void OpenMarket()
        {
            try
            {
                Process.Start(new ProcessStartInfo(MarketClient.MarketUrl) { UseShellExecute = true });
            }
            catch (Exception)
            {
                MessageBox.Show(this, MarketClient.MarketUrl, "请在浏览器中打开算力市场",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void UpdateMachineButton()
        {
            if (_viewMachines == null)
                return;
            var row = _grid.CurrentRow == null ? null : _grid.CurrentRow.Tag as StockRow;
            _viewMachines.Enabled = row != null && row.RentableOffers(_maxPrice.Value).Any();
        }

        private void RentRow(StockRow row)
        {
            if (row == null || _authorization == null)
                return;
            MachineOffer best = row.RentableOffers(_maxPrice.Value).FirstOrDefault();
            if (best != null)
                _rentalPage(best, row.Region.Name);
        }

        private void ViewMachineDetails()
        {
            var row = _grid.CurrentRow == null ? null : _grid.CurrentRow.Tag as StockRow;
            if (row == null || _authorization == null)
                return;
            List<MachineOffer> offers = row.RentableOffers(_maxPrice.Value).ToList();
            if (offers.Count == 0)
                return;

            using (var dialog = new MachineOffersForm(row.Region.Name, row.Stock.Model, offers))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedOffer != null)
                    _rentalPage(dialog.SelectedOffer, row.Region.Name);
            }
        }

        private void ShowRentalPage(MachineOffer offer, string regionName)
        {
            try
            {
                using (var page = new RentalPageForm(offer, regionName, _authorization, _sessionStore.BrowserDataFolder,
                    _rentalSettings.Load()))
                    page.ShowDialog(this);
            }
            catch (Exception)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(offer.RentalUrl) { UseShellExecute = true });
                }
                catch (Exception)
                {
                    MessageBox.Show(this, offer.RentalUrl, "请在浏览器打开租用页",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private string ShowOfficialLogin(IWin32Window owner)
        {
            using (var dialog = new AutoDLLoginForm(_sessionStore.BrowserDataFolder))
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Authorization : null;
        }

        private bool PromptLogin()
        {
            if (_busy)
                return false;
            if (_running)
                PauseMonitoring();

            try
            {
                string authorization = _loginDialog(this);
                return authorization != null && UseLogin(authorization, true);
            }
            catch (Exception)
            {
                _problem = "无法打开官方登录页，请重试或使用手动授权";
                _statusText = "登录页打开失败";
                RefreshView();
                return false;
            }
        }

        private void PromptManualAuthorization()
        {
            if (_busy)
                return;
            if (_running)
                PauseMonitoring();
            using (var dialog = new ManualAuthorizationForm())
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    UseLogin(dialog.Authorization, false);
            }
        }

        private bool UseLogin(string authorization, bool verified)
        {
            string value = MarketClient.NormalizeAuthorization(authorization);
            if (value == null)
                return false;

            ForgetSavedLogin();
            _authorization = value;
            _authorizationVerified = verified;
            _loginExpired = false;
            _state.Invalidate();
            _problem = null;
            _statusText = verified ? "已登录，等待开始" : "授权待验证";
            SaveCurrentLogin();
            RefreshView();
            return true;
        }

        private void RememberLoginChanged(object sender, EventArgs e)
        {
            if (_rememberLogin.Checked)
                SaveCurrentLogin();
            else
                ForgetSavedLogin();
            RefreshView();
        }

        private void SaveCurrentLogin()
        {
            if (!_rememberLogin.Checked || !_authorizationVerified || _authorization == null || _sessionSaved)
                return;

            _sessionSaved = _sessionStore.Save(_authorization);
            _sessionMessage = _sessionSaved ? null : "登录可用，但本机暂时无法保存登录状态。";
        }

        private void ForgetSavedLogin()
        {
            _sessionSaved = false;
            _sessionMessage = _sessionStore.Clear() ? null : "清除本地登录状态失败，请再次尝试退出登录。";
        }

        private void Logout()
        {
            StopPolling();
            _authorization = null;
            _authorizationVerified = false;
            _loginExpired = false;
            ForgetSavedLogin();
            _problem = null;
            _statusText = "已退出本机登录";
            RefreshView();
        }

        private void StopPolling()
        {
            _running = false;
            _nextPoll = DateTime.MaxValue;
            if (_pollCancellation != null)
                _pollCancellation.Cancel();
            _state.Invalidate();
        }

        private void PauseMonitoring()
        {
            StopPolling();
            _problem = null;
            _statusText = "已暂停";
            RefreshView();
        }

        private async void StartStopClicked(object sender, EventArgs e)
        {
            if (_running)
            {
                PauseMonitoring();
                return;
            }

            if (_busy || (_authorization == null && !PromptLogin()))
                return;
            _running = true;
            await PollAsync(_authorization);
        }

        private async void RefreshClicked(object sender, EventArgs e)
        {
            if (!_busy && (_authorization != null || PromptLogin()))
                await PollAsync(_authorization);
        }

        private async void TimerTick(object sender, EventArgs e)
        {
            if (_running && !_busy && DateTime.Now >= _nextPoll)
            {
                if (_state.LastSuccess.HasValue &&
                    DateTime.Now - _state.LastSuccess.Value > TimeSpan.FromMinutes(2) +
                        TimeSpan.FromSeconds((double)_interval.Value))
                    _state.Invalidate();
                await PollAsync(_authorization);
            }
            else
            {
                UpdateFooter();
            }
        }

        private async Task PollAsync(string authorization)
        {
            _busy = true;
            _pollCancellation = new CancellationTokenSource();
            CancellationToken cancellation = _pollCancellation.Token;
            int retrySeconds = 0;
            _statusText = "正在查询 AutoDL 库存和报价…";
            _problem = null;
            RefreshView();

            try
            {
                if (_catalog == null || DateTime.Now - _catalogTime >= TimeSpan.FromMinutes(15))
                {
                    MarketCatalog catalog = await _client.GetCatalogAsync(cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    _catalog = catalog;
                    _catalogTime = DateTime.Now;
                    PopulateFilters();
                }

                List<RegionPoll> results = await _client.PollAsync(_catalog.Regions, authorization, cancellation);
                cancellation.ThrowIfCancellationRequested();
                _state.ApplyCycle(results);
                int current = _state.CountCurrent(_catalog.Regions);
                _statusText = String.Format("已更新 {0}/{1} 个地区", current, _catalog.Regions.Count);
                if (current == 0)
                    retrySeconds = 60;
                else
                {
                    _authorizationVerified = true;
                    SaveCurrentLogin();
                }
            }
            catch (OperationCanceledException)
            {
                // The pause or close action has already updated the state.
            }
            catch (MarketException ex)
            {
                if (!cancellation.IsCancellationRequested)
                {
                    _state.Invalidate();
                    _problem = ex.Message;
                    _statusText = "本次查询失败";
                    retrySeconds = Math.Max(60, ex.RetrySeconds);
                    if (ex.Failure == MarketFailure.Authorization)
                    {
                        _running = false;
                        _authorization = null;
                        _authorizationVerified = false;
                        _loginExpired = true;
                        ForgetSavedLogin();
                        _statusText = "需要重新登录";
                    }
                }
            }
            catch (Exception ex)
            {
                if (!cancellation.IsCancellationRequested)
                {
                    _state.Invalidate();
                    _problem = "查询遇到异常（" + ex.GetType().Name + "），请稍后重试";
                    _statusText = "本次查询失败";
                    retrySeconds = 60;
                }
            }
            finally
            {
                _busy = false;
                _pollCancellation.Dispose();
                _pollCancellation = null;
                if (!_closing)
                {
                    _nextPoll = _running
                        ? DateTime.Now.AddSeconds(Math.Max((double)_interval.Value, retrySeconds))
                        : DateTime.MaxValue;
                    RefreshView();
                }
            }
        }

        private void PopulateFilters()
        {
            string modelText = _model.Text;
            string regionId = SelectedRegionId();
            _updatingFilters = true;
            try
            {
                _model.BeginUpdate();
                _model.Items.Clear();
                AddModelFilterOptions();
                foreach (string name in _catalog.MemoryByModel.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                    _model.Items.Add(name);
                _model.Text = modelText;
                _model.EndUpdate();

                _region.BeginUpdate();
                _region.Items.Clear();
                _region.Items.Add(_allRegions);
                int selected = 0;
                foreach (MarketRegion region in _catalog.Regions)
                {
                    int index = _region.Items.Add(region);
                    if (region.Id == regionId)
                        selected = index;
                }
                _region.SelectedIndex = selected;
                _region.EndUpdate();
            }
            finally
            {
                _updatingFilters = false;
            }
        }

        private string SelectedRegionId()
        {
            var selected = _region.SelectedItem as MarketRegion;
            return selected == null ? "" : selected.Id;
        }

        private void AddModelFilterOptions()
        {
            _model.Items.AddRange(new object[]
            {
                ModelFilter.AllModels, ModelFilter.AllGpuModels, ModelFilter.AllCpuModels
            });
        }

        private List<MarketRegion> SelectedRegions()
        {
            if (_catalog == null)
                return new List<MarketRegion>();
            string id = SelectedRegionId();
            return _catalog.Regions.Where(region => id.Length == 0 || region.Id == id).ToList();
        }

        private void FiltersChanged(object sender, EventArgs e)
        {
            if (!_updatingFilters)
                RefreshView();
        }

        private void RefreshView()
        {
            if (_closing)
                return;

            UpdateLoginControls();
            _interval.Enabled = !_running && !_busy;
            _startStop.Enabled = _running || !_busy;
            _startStop.Text = _running ? "暂停监控" : (_busy ? "查询中…" : "开始监控");
            _refresh.Enabled = !_busy;

            List<MarketRegion> scope = SelectedRegions();
            string modelQuery = _model.Text;
            bool exactModel = _model.SelectedIndex > 0 && _model.Text == (_model.SelectedItem as string);
            List<StockRow> rows = _state.Rows(scope, modelQuery, exactModel).ToList();
            decimal maximumPrice = _maxPrice.Value;
            int currentRegions = _state.CountCurrent(scope);
            string regionError = _state.FirstError(scope);
            var available = rows.Where(row => row.CurrentIdle(maximumPrice) > 0).ToList();
            bool uncertainPrice = rows.Any(row => row.PriceUncertain);
            bool normalPrice = rows.Any(row => row.Current && row.LowestPrice.HasValue && !row.AccountLevelKnown);
            string freshness = String.Format("已更新 {0}/{1} 个地区", currentRegions, scope.Count);
            if (scope.Count > 0 && currentRegions < scope.Count)
                freshness += " · 部分数据待更新";
            if (uncertainPrice)
                freshness += " · 部分报价待确认";
            if (normalPrice)
                freshness += " · 普通报价（会员等级待确认）";

            if (available.Count > 0)
            {
                int models = available.Select(row => row.Stock.Model).Distinct().Count();
                int regions = available.Select(row => row.Region.Id).Distinct().Count();
                long gpuIdle = available.Where(row => !row.Stock.IsCpu).Sum(row => row.CurrentIdle(maximumPrice));
                long cpuIdle = available.Where(row => row.Stock.IsCpu).Sum(row => row.CurrentIdle(maximumPrice));
                var quantities = new List<string>();
                if (gpuIdle > 0)
                    quantities.Add(String.Format("{0:N0} 张空闲 GPU", gpuIdle));
                if (cpuIdle > 0)
                    quantities.Add(String.Format("CPU 余量 {0:N0}", cpuIdle));

                string prefix = _running
                    ? (maximumPrice > 0 ? "有符合价位的算力" : "有可用算力")
                    : "最近查询";
                string title = prefix + "  " + String.Join(" · ", quantities);
                SetBanner(title, String.Format("{0} 个型号 · {1} 个地区有余量　/　{2}", models, regions, freshness),
                    GreenTint, Green);
            }
            else if (scope.Count > 0 && currentRegions == scope.Count)
            {
                string title = "暂无空闲算力";
                if (rows.Count == 0)
                    title = "当前筛选暂无匹配资源";
                else if (maximumPrice > 0 && uncertainPrice)
                    title = "部分报价暂不可确认";
                else if (maximumPrice > 0)
                    title = "暂无符合限价的可租资源";
                else if (rows.All(row => row.Stock.IsCpu))
                    title = "暂无可租 CPU";
                else if (rows.All(row => !row.Stock.IsCpu))
                    title = "暂无空闲 GPU";
                bool quotePending = maximumPrice > 0 && uncertainPrice;
                SetBanner(title, freshness + (_running ? " · 持续监控中" : " · 单次查询结果"),
                    quotePending ? GoldTint : BlueTint, quotePending ? GoldInk : Ink);
            }
            else
            {
                string title;
                string detail;
                string issue = _problem ?? regionError;
                if (issue != null)
                {
                    title = "库存暂不可确认";
                    detail = issue;
                }
                else if (_busy)
                {
                    title = "正在读取算力市场";
                    detail = "获取各公开地区的算力库存和主机报价，请稍候。";
                }
                else if (_statusText == "已暂停")
                {
                    title = "监控已暂停";
                    detail = "表格显示此前查询记录，点击开始监控即可继续刷新。";
                }
                else
                {
                    title = "等待开始监控";
                    detail = _authorization == null
                        ? "点击「登录 AutoDL」完成账号登录后即可开始监控。"
                        : "账号已准备就绪，点击开始监控即可查询。";
                }
                SetBanner(title, detail, issue == null ? BlueTint : GoldTint, issue == null ? Ink : GoldInk);
            }

            DrawRows(rows, maximumPrice);
            DrawEvents(scope, modelQuery, exactModel, maximumPrice);
            UpdateMachineButton();
            UpdateFooter();
        }

        private void UpdateLoginControls()
        {
            if (_authorization == null)
            {
                _accountStatus.Text = _loginExpired ? "登录已过期" : "未登录";
                _accountStatus.ForeColor = _loginExpired ? GoldInk : Muted;
            }
            else
            {
                _accountStatus.ForeColor = Green;
                if (_authorizationVerified)
                    _accountStatus.Text = _sessionSaved ? "已登录 · 已记住" : "已登录";
                else
                    _accountStatus.Text = _sessionSaved ? "已恢复登录 · 待验证" : "授权待验证";
            }

            _loginButton.Text = _authorization == null ? "登录 AutoDL" : "切换账号";
            _loginButton.Enabled = !_busy;
            _manualAuthorization.Enabled = !_busy;
            _logoutButton.Enabled = _authorization != null || _sessionSaved || _sessionMessage != null;

            if (_sessionMessage != null)
                _loginHint.Text = _sessionMessage;
            else if (!_rememberLogin.Checked)
                _loginHint.Text = "登录状态仅在本次运行期间使用。";
            else if (_sessionSaved)
                _loginHint.Text = "登录状态已使用 Windows 账户加密保存。";
            else
                _loginHint.Text = "在 AutoDL 官方页面登录，成功后自动记住登录状态。";
        }

        private void SetBanner(string title, string detail, Color background, Color foreground)
        {
            _banner.BackColor = background;
            _headline.Text = title;
            _headline.ForeColor = foreground;
            _detail.Text = detail;
            _detail.ForeColor = foreground;
        }

        private void DrawRows(IEnumerable<StockRow> rows, decimal maximumPrice)
        {
            string selectedKey = null;
            if (_grid.CurrentRow != null && _grid.CurrentRow.Tag is StockRow)
                selectedKey = ((StockRow)_grid.CurrentRow.Tag).Key;
            int scroll = _grid.FirstDisplayedScrollingRowIndex;

            _grid.Columns[3].HeaderText = maximumPrice > 0 ? "符合余量" : "空闲";
            var visible = rows
                .Where(row => maximumPrice <= 0 || row.CurrentIdle(maximumPrice) > 0)
                .Where(row => !_onlyAvailable.Checked || row.CurrentIdle(maximumPrice) > 0)
                .OrderBy(row => !row.Current);
            var sorted = (_sortByPrice.Checked
                    ? visible.ThenBy(row => row.LowestPrice ?? Decimal.MaxValue)
                    : visible.ThenByDescending(row => row.IdleAtSnapshot(maximumPrice)))
                .ThenBy(row => row.Stock.Model, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Region.Name);

            _grid.SuspendLayout();
            try
            {
                _grid.Rows.Clear();
                DataGridViewRow selected = null;
                foreach (StockRow row in sorted)
                {
                    string price = row.LowestPrice.HasValue ? MachineOffer.FormatPrice(row.LowestPrice) :
                        (row.PriceUncertain ? "待确认" : "—");
                    string rent = row.RentableOffers(maximumPrice).Any() ? "去租用" : "";
                    int index = _grid.Rows.Add(row.Stock.Model, row.Region.Name, FormatMemory(row.Stock.Model),
                        row.IdleAtSnapshot(maximumPrice), row.Stock.Total, price, StockStatus(row),
                        row.CheckedAt.ToString("HH:mm:ss"), rent);
                    DataGridViewRow element = _grid.Rows[index];
                    element.Tag = row;
                    if (row.QuoteError != null)
                        element.Cells[5].ToolTipText = row.QuoteError;
                    else if (!row.AccountLevelKnown && row.LowestPrice.HasValue)
                        element.Cells[5].ToolTipText = "会员等级待确认，显示普通报价";
                    if (!row.Current)
                    {
                        element.DefaultCellStyle.BackColor = Color.FromArgb(252, 249, 241);
                        element.DefaultCellStyle.ForeColor = Muted;
                    }
                    else if (row.CurrentIdle(maximumPrice) > 0)
                    {
                        element.DefaultCellStyle.BackColor = Color.FromArgb(235, 249, 241);
                        element.Cells[3].Style.ForeColor = Green;
                        element.Cells[6].Style.ForeColor = Green;
                    }
                    else
                    {
                        element.DefaultCellStyle.ForeColor = Muted;
                    }
                    if (row.Key == selectedKey)
                        selected = element;
                }

                _grid.ClearSelection();
                if (selected != null)
                {
                    _grid.CurrentCell = selected.Cells[0];
                    selected.Selected = true;
                }
                if (scroll >= 0 && _grid.Rows.Count > 0 && _grid.IsHandleCreated)
                    _grid.FirstDisplayedScrollingRowIndex = Math.Min(scroll, _grid.Rows.Count - 1);
            }
            finally
            {
                _grid.ResumeLayout();
            }
        }

        private static string StockStatus(StockRow row)
        {
            if (!row.Current)
                return "旧数据";
            long idle = row.CurrentIdle(0);
            if (row.Stock.Total == 0 && idle == 0)
                return "无资源";
            if (row.Stock.Idle > 0 && idle == 0)
                return "暂无可租";
            if (row.Stock.IsCpu)
                return idle > 0 ? "可租" : "无余量";
            return idle > 0 ? "有卡" : "无卡";
        }

        private string FormatMemory(string model)
        {
            long bytes;
            if (ResourceStock.IsCpuModel(model) || _catalog == null ||
                !_catalog.MemoryByModel.TryGetValue(model, out bytes) || bytes <= 0)
                return "—";
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            return gb.ToString("0.#", CultureInfo.InvariantCulture) + " GB";
        }

        private void DrawEvents(IEnumerable<MarketRegion> scope, string modelQuery, bool exactModel, decimal maximumPrice)
        {
            _events.BeginUpdate();
            try
            {
                _events.Items.Clear();
                foreach (StockEvent item in _state.Events(scope, modelQuery, 50, exactModel, maximumPrice))
                {
                    string availability = item.IsCpu ? "余量 " + item.Idle : item.Idle + " 张空闲";
                    if (item.PricePerHour.HasValue)
                        availability += " · ¥" + MachineOffer.FormatPrice(item.PricePerHour) + "/时";
                    _events.Items.Add(String.Format("{0:HH:mm:ss}   {1}   {2}   ·   {3}",
                        item.Time, item.Region.Name, item.Model, availability));
                }
                if (_events.Items.Count == 0)
                    _events.Items.Add("当前筛选暂无可租记录");
            }
            finally
            {
                _events.EndUpdate();
            }
        }

        private void UpdateFooter()
        {
            if (_closing)
                return;

            _status.Text = _running && !_busy ? "监控中 · " + _statusText : _statusText;
            _updated.Text = _state.LastSuccess.HasValue
                ? "最近成功 " + _state.LastSuccess.Value.ToString("HH:mm:ss")
                : "尚未获取库存";
            if (_busy)
                _next.Text = "查询中";
            else if (_running)
                _next.Text = Math.Max(0, Math.Ceiling((_nextPoll - DateTime.Now).TotalSeconds)) + " 秒后刷新";
            else
                _next.Text = "自动刷新已停止";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _closing = true;
            _timer.Stop();
            if (_pollCancellation != null)
                _pollCancellation.Cancel();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _client.Dispose();
            _timer.Dispose();
            base.OnFormClosed(e);
        }

        private sealed class StockGrid : DataGridView
        {
            public StockGrid()
            {
                DoubleBuffered = true;
            }
        }
    }
}
