using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AutoDLMonitor
{
    internal static class Verification
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            try
            {
                if (args.Length > 0 && args[0] == "--public")
                    VerifyPublicApi().GetAwaiter().GetResult();
                else if (args.Length > 0 && args[0] == "--ui")
                    VerifyWindow(args.Length > 1 ? args[1] : null);
                else if (args.Length > 0 && args[0] == "--login")
                    VerifyEmbeddedLogin();
                else if (args.Length > 0 && args[0] == "--login-page")
                    VerifyLoginPage(args.Length > 1 ? args[1] : null);
                else if (args.Length > 0 && args[0] == "--rental")
                    VerifyRentalPage();
                else
                    VerifyCore().GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        private static async Task VerifyCore()
        {
            var fixture = new FixtureHandler();
            using (var client = new MarketClient(fixture))
            {
                MarketCatalog catalog = await client.GetCatalogAsync(CancellationToken.None);
                Check(catalog.Regions.Count == 3, "Only public market regions should be included.");
                Check(catalog.Regions[0].Signs.SequenceEqual(new[] { "west-B", "west-C" }),
                    "All region signs in a market district must be grouped.");
                Check(catalog.MemoryByModel["RTX 4090"] == 24L * 1024 * 1024 * 1024,
                    "GPU memory is returned in bytes.");
                Check(catalog.MemoryByModel.ContainsKey("CPU") &&
                    catalog.MemoryByModel.ContainsKey("CPU-close-HT"), "Both CPU models must be listed.");
                Check(MarketClient.NormalizeAuthorization(" Authorization: fixture-token ") == "fixture-token",
                    "A copied header line should be accepted.");
                Check(MarketClient.NormalizeAuthorization("bad\r\nheader") == null,
                    "Multiline headers should be rejected.");
                Check(AutoDLLoginForm.IsOfficialApi("https://www.autodl.com/api/v1/user/detail"),
                    "Official HTTPS API requests are eligible for login capture.");
                Check(!AutoDLLoginForm.IsOfficialApi("https://autodl.com.example.org/api/v1/user/detail") &&
                    !AutoDLLoginForm.IsOfficialApi("http://www.autodl.com/api/v1/user/detail") &&
                    !AutoDLLoginForm.IsOfficialApi("https://www.autodl.com/login"),
                    "Login capture must be restricted to the genuine HTTPS API.");
                await client.ValidateAuthorizationAsync("fixture-token", CancellationToken.None);

                var state = new MonitorState();
                List<RegionPoll> first = await client.PollAsync(catalog.Regions, "fixture-token", CancellationToken.None);
                state.ApplyCycle(first);
                Check(state.CountCurrent(catalog.Regions) == 3, "All successful districts should be current.");
                Check(state.Rows(catalog.Regions, "4090").Count() == 3, "Substring model filtering.");
                Check(state.Rows(catalog.Regions, "RTX 4090", true).Count() == 2, "Exact model selection.");
                Check(state.Rows(catalog.Regions, "4090D,5090").Count() == 3, "Multiple model search.");
                Check(state.Rows(catalog.Regions, ModelFilter.AllCpuModels).Count() == 2,
                    "The CPU category must include both CPU models.");
                Check(state.Rows(catalog.Regions, ModelFilter.AllGpuModels).Count() == 8,
                    "The GPU category must retain all GPU models.");
                Check(state.Rows(catalog.Regions, "CPU", true).Single().Stock.Idle == 99,
                    "CPU inventory should use the market count.");
                StockRow cpu = state.Rows(catalog.Regions, "CPU", true).Single();
                Check(cpu.LowestPrice == 0.4m && cpu.CurrentIdle(0.5m) == 40,
                    "CPU price filtering must count only hosts inside the limit.");
                Check(cpu.RentableOffers(0.5m).Single().RentalUrl ==
                    "https://www.autodl.com/create/cq-A1/cpu-cheap/1/payg", "Rental links must identify the selected host.");
                Check(cpu.RentableOffers(0).Select(offer => offer.MaxExpansionGb).SequenceEqual(new long?[] { 300, 0 }),
                    "Read the expansion limit in whole GB for each machine, including hosts without expansion.");
                StockRow gpu = state.Rows(catalog.Regions, "4090D").Single();
                Check(gpu.RentableOffers(0).Single().MaxExpansionGb == null,
                    "A missing capacity must remain unknown.");
                Check(gpu.LowestPrice == 1.7m && gpu.CurrentIdle(0) == 1,
                    "Use the account's member-level quote and exclude unavailable hosts.");
                Check(fixture.MachinePageRequests > catalog.Regions.Count,
                    "All machine quote pages must be collected.");
                Check(state.Rows(catalog.Regions, "Future GPU").Single().Stock.Idle == 2,
                    "New stock models should be shown even before the catalog lists them.");
                Check(state.Rows(catalog.Regions, "Future GPU").Single().LowestPrice == 0.95m,
                    "The legacy hourly price field must be supported.");
                int initialEvents = state.Events(catalog.Regions, "", 100).Count();
                state.ApplyCycle(first);
                Check(state.Events(catalog.Regions, "", 100).Count() == initialEvents,
                    "Repeated positive stock should not add duplicate events.");

                fixture.FailQuoteWest = true;
                state.ApplyCycle(await client.PollAsync(catalog.Regions, "fixture-token", CancellationToken.None));
                StockRow uncertain = state.Rows(catalog.Regions, "4090D").Single();
                Check(uncertain.Current && uncertain.PriceUncertain && uncertain.CurrentIdle(0) == 1 &&
                    uncertain.CurrentIdle(2m) == 0, "Failed prices must not qualify for a price limit.");
                fixture.FailQuoteWest = false;

                fixture.FailWest = true;
                state.ApplyCycle(await client.PollAsync(catalog.Regions, "fixture-token", CancellationToken.None));
                Check(state.CountCurrent(catalog.Regions) == 2, "Failures should leave other districts current.");
                Check(state.Rows(catalog.Regions, "4090D").Single().Current == false,
                    "A failed district must preserve prior stock only as stale data.");
                fixture.FailWest = false;
                fixture.WestIdle = 3;
                fixture.WestCpuIdle = 4;
                state.ApplyCycle(await client.PollAsync(catalog.Regions, "fixture-token", CancellationToken.None));
                Check(state.Events(catalog.Regions, "RTX 4090", 100, true).Single().PricePerHour == 1.6m,
                    "A zero-to-positive transition must include its actual available price.");
                Check(state.Rows(catalog.Regions, "RTX 4090", true).Sum(row => row.CurrentIdle(2m)) == 1,
                    "An aggregate inventory must distinguish different host prices.");
                Check(state.Events(catalog.Regions, "CPU-close-HT", 100, true).Single().Idle == 4,
                    "A newly available CPU model must create an event.");
                fixture.WestCheapPrice = 1400;
                state.ApplyCycle(await client.PollAsync(catalog.Regions, "fixture-token", CancellationToken.None));
                Check(state.Events(catalog.Regions, "RTX 4090", 100, true, 1.5m).Single().PricePerHour == 1.4m,
                    "A price reduction must produce a matching event even when inventory remains positive.");

                fixture.InvalidStock = true;
                List<RegionPoll> invalid = await client.PollAsync(catalog.Regions, "fixture-token", CancellationToken.None);
                Check(invalid.All(region => !region.Succeeded), "Malformed stock must never become a zero count.");
                fixture.InvalidStock = false;

                fixture.DenyAuthorization = true;
                await ExpectFailure(client, catalog.Regions[0], MarketFailure.Authorization);
                fixture.DenyAuthorization = false;
                fixture.RateLimited = true;
                await ExpectFailure(client, catalog.Regions[0], MarketFailure.RateLimit);
            }
            VerifySessionStorage();
            Console.WriteLine("Core verification passed (stock, machine prices, membership discounts, pagination, price filters and session).");
        }

        private static string NewTestDirectory()
        {
            return Path.Combine(Path.GetTempPath(), "AutoDLVerify-" + Guid.NewGuid().ToString("N"));
        }

        private static void VerifySessionStorage()
        {
            string directory = NewTestDirectory();
            var store = new LoginSessionStore(directory);
            try
            {
                Check(store.Load() == null, "A fresh user session starts signed out.");
                Check(store.Save("fixture-token"), "Protect and save the session with Windows DPAPI.");
                Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "session.dat")))
                    .Contains("fixture-token"), "The token must be encrypted on disk.");
                Check(new LoginSessionStore(directory).Load() == "fixture-token",
                    "A new app session should restore the encrypted credential.");
                Check(store.Save("replacement-token") && store.Load() == "replacement-token",
                    "Switching accounts must replace the saved credential.");
                var settings = new RentalPresetStore(directory);
                Check(settings.Load() == RentalPreset.Default, "Fresh installations use the previous rental environment.");
                var json = new JavaScriptSerializer();
                var preset = RentalPreset.Parse(json.DeserializeObject(
                    @"{""image"":[""PyTorch"",""2.1.2"",""3.10(ubuntu22.04)"",""12.1""],""expansionGb"":120}"));
                Check(settings.Save(preset) && !settings.Save(null), "Only valid rental settings should be saved.");
                Check(store.Clear() && store.Load() == null, "Logout must remove the saved credential.");
                Check(new RentalPresetStore(directory).Load().Description() == preset.Description(),
                    "Rental settings must survive logout and restart.");
                File.WriteAllText(Path.Combine(directory, "rental-settings.json"), "invalid");
                Check(settings.Load() == RentalPreset.Default, "Invalid settings must fall back to the default preset.");
            }
            finally
            {
                store.Clear();
                if (Directory.Exists(directory))
                {
                    File.Delete(Path.Combine(directory, "rental-settings.json"));
                    Directory.Delete(directory);
                }
            }
        }

        private static async Task ExpectFailure(MarketClient client, MarketRegion region, MarketFailure expected)
        {
            try
            {
                await client.GetRegionStockAsync(region, "fixture-token", CancellationToken.None);
                throw new Exception("Expected failure: " + expected);
            }
            catch (MarketException ex)
            {
                Check(ex.Failure == expected, "Unexpected failure kind: " + ex.Failure);
                if (expected == MarketFailure.RateLimit)
                    Check(ex.RetrySeconds >= 60, "A rate limit must schedule a delayed retry.");
            }
        }

        private static async Task VerifyPublicApi()
        {
            using (var client = new MarketClient())
            {
                MarketCatalog catalog = await client.GetCatalogAsync(CancellationToken.None);
                Console.WriteLine("Live catalog: {0} public districts, {1} compute models.",
                    catalog.Regions.Count, catalog.MemoryByModel.Count);
                Console.WriteLine("CPU models: " + String.Join(", ",
                    catalog.MemoryByModel.Keys.Where(ResourceStock.IsCpuModel)));
                Console.WriteLine("Districts: " + String.Join(", ", catalog.Regions.Select(region => region.Name)));
                try
                {
                    await client.GetRegionStockAsync(catalog.Regions[0], null, CancellationToken.None);
                    Console.WriteLine("The market accepted anonymous stock requests.");
                }
                catch (MarketException ex)
                {
                    Check(ex.Failure == MarketFailure.Authorization,
                        "Unexpected response to an anonymous stock query.");
                    Console.WriteLine("Live stock endpoint confirmed: webpage authorization required.");
                }
                try
                {
                    await client.GetMachineOffersAsync(catalog.Regions[0], new[] { "RTX 4090" }, null,
                        "normal_user", CancellationToken.None);
                    Console.WriteLine("The market accepted anonymous quote requests.");
                }
                catch (MarketException ex)
                {
                    Check(ex.Failure == MarketFailure.Authorization, "Unexpected anonymous quote response.");
                    Console.WriteLine("Live machine quote endpoint confirmed: webpage authorization required.");
                }
            }
        }

        private static void VerifyWindow(string previewPath)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Exception failure = null;
            var fixture = new FixtureHandler();
            string directory = NewTestDirectory();
            var store = new LoginSessionStore(directory);
            Check(store.Save("fixture-token"), "Create a saved login for this isolated UI test.");
            int loginCalls = 0;
            Func<IWin32Window, string> login = delegate
            {
                loginCalls++;
                return "fixture-token";
            };
            MachineOffer clickedOffer = null;
            Action<MachineOffer, string> rent = delegate(MachineOffer offer, string regionName)
            {
                clickedOffer = offer;
            };
            try
            {
                using (var form = new MonitorForm(new MarketClient(fixture), store, login, rent))
                {
                    form.Text += " (test fixture)";
                    form.ShowInTaskbar = false;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-3000, -3000);
                    form.Shown += async delegate
                    {
                        try
                        {
                            var account = Find<Label>(form, "accountStatus");
                            var loginButton = Find<Button>(form, "login");
                            var logout = Find<Button>(form, "logout");
                            var remember = Find<CheckBox>(form, "rememberLogin");
                            var start = Find<Button>(form, "startStop");
                            var refresh = Find<Button>(form, "refresh");
                            var headline = Find<Label>(form, "availabilityHeadline");
                            var model = Find<ComboBox>(form, "modelFilter");
                            var region = Find<ComboBox>(form, "regionFilter");
                            var onlyAvailable = Find<CheckBox>(form, "onlyAvailable");
                            var maximumPrice = Find<NumericUpDown>(form, "maxHourlyPrice");
                            var sortByPrice = Find<CheckBox>(form, "sortByPrice");
                            var grid = Find<DataGridView>(form, "stockGrid");
                            var events = Find<ListBox>(form, "stockEvents");
                            Check(Find<Button>(form, "rentalSettings").Enabled, "Rental settings must be accessible from the header.");
                            Check(Find<Label>(form, "rentalSummary").Text.Contains("Miniconda3"),
                                "The header must show the currently saved environment.");

                            Check(account.Text.Contains("已恢复登录"), "Opening the app should restore its saved login.");
                            start.PerformClick();
                            await WaitUntil(() => refresh.Enabled && grid.Rows.Count == 10);
                            Check(loginCalls == 0 && account.Text.Contains("已登录"),
                                "Starting with a valid saved session must not open the login dialog.");
                            remember.Checked = false;
                            Check(store.Load() == null && account.Text == "已登录",
                                "Disabling remember must preserve only the current in-memory login.");
                            remember.Checked = true;
                            Check(store.Load() == "fixture-token", "Re-enable remembered login.");
                            Check(headline.Text.Contains("6 张空闲 GPU") && headline.Text.Contains("CPU 余量 99"),
                                "The dashboard must summarize GPU and CPU counts separately.");
                            if (previewPath != null)
                            {
                                using (var bitmap = new Bitmap(form.Width, form.Height))
                                {
                                    form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                                    bitmap.Save(previewPath, ImageFormat.Png);
                                }
                            }

                            model.SelectedItem = ModelFilter.AllCpuModels;
                            Check(grid.Rows.Count == 2 && headline.Text.Contains("CPU 余量 99"),
                                "CPU category filter.");
                            Check(grid.Rows.Cast<DataGridViewRow>().All(row => (string)row.Cells[2].Value == "—"),
                                "CPU stock must have an empty VRAM display, including CPU-close-HT.");
                            Check(grid.Rows.Cast<DataGridViewRow>().Any(row => (string)row.Cells[0].Value == "CPU" &&
                                (string)row.Cells[6].Value == "可租" && (string)row.Cells[5].Value == "0.40"),
                                "Available CPU stock must display its actual hourly quote.");
                            maximumPrice.Value = 0.5m;
                            Check(grid.Rows.Count == 1 && headline.Text.Contains("CPU 余量 40") &&
                                Convert.ToInt64(grid.Rows[0].Cells[3].Value) == 40, "Price cap must filter CPU units.");
                            ClickRentLink(grid, 0);
                            Check(clickedOffer != null && clickedOffer.MachineId == "cpu-cheap" &&
                                clickedOffer.RentalUrl.Contains("/create/cq-A1/cpu-cheap/1/payg"),
                                "The CPU rental action must open the matching cheapest machine.");
                            maximumPrice.Value = 0;
                            model.SelectedItem = "CPU-close-HT";
                            Check(grid.Rows.Count == 1 && headline.Text == "暂无可租 CPU", "Exact CPU model dropdown.");
                            onlyAvailable.Checked = true;
                            Check(grid.Rows.Count == 0, "Hide unavailable CPU stock.");

                            fixture.WestCpuIdle = 4;
                            refresh.PerformClick();
                            await WaitUntil(() => refresh.Enabled && grid.Rows.Count == 1);
                            Check(headline.Text.Contains("CPU 余量 4"), "New CPU inventory summary.");
                            Check(events.Items.Cast<string>().Any(line => line.Contains("CPU-close-HT") &&
                                line.Contains("余量 4")), "Visible CPU restock event.");
                            model.SelectedItem = ModelFilter.AllGpuModels;
                            Check(grid.Rows.Count == 4 && headline.Text.Contains("6 张空闲 GPU") &&
                                !headline.Text.Contains("CPU"), "GPU category filter.");
                            onlyAvailable.Checked = false;

                            model.Text = "4090D";
                            Check(grid.Rows.Count == 1 && headline.Text.Contains("1 张空闲 GPU"), "Live model search.");
                            model.SelectedItem = "RTX 4090";
                            Check(grid.Rows.Count == 2 && headline.Text == "暂无空闲 GPU", "Exact model dropdown.");
                            onlyAvailable.Checked = true;
                            Check(grid.Rows.Count == 0, "Hide unavailable stock.");

                            fixture.WestIdle = 3;
                            refresh.PerformClick();
                            await WaitUntil(() => refresh.Enabled && grid.Rows.Count == 1);
                            Check(headline.Text.Contains("3 张空闲 GPU"), "Refresh and newly available stock.");
                            Check(events.Items.Cast<string>().Any(line => line.Contains("¥1.60/时")),
                                "A restock event must include the current lowest quote.");
                            maximumPrice.Value = 2m;
                            Check(grid.Rows.Count == 1 && headline.Text.Contains("1 张空闲 GPU") &&
                                (string)grid.Rows[0].Cells[5].Value == "1.60", "GPU price cap and actual quoted price.");
                            ClickRentLink(grid, 0);
                            Check(clickedOffer != null && clickedOffer.MachineId == "west-cheap",
                                "Rent must use the qualifying GPU machine.");
                            maximumPrice.Value = 1.5m;
                            Check(grid.Rows.Count == 0 && headline.Text == "暂无符合限价的可租资源",
                                "An over-budget host must not be shown as rentable.");
                            fixture.WestCheapPrice = 1400;
                            refresh.PerformClick();
                            await WaitUntil(() => refresh.Enabled && grid.Rows.Count == 1);
                            Check(headline.Text.Contains("1 张空闲 GPU") && events.Items.Cast<string>()
                                .Any(line => line.Contains("¥1.40/时")), "A price drop should trigger a matching alert.");
                            maximumPrice.Value = 0;
                            model.SelectedItem = ModelFilter.AllModels;
                            sortByPrice.Checked = true;
                            Check((string)grid.Rows[0].Cells[5].Value == "0.40", "Price sorting should start with the lowest quote.");
                            sortByPrice.Checked = false;
                            model.SelectedItem = "RTX 4090";
                            region.SelectedIndex = 2;
                            Check(grid.Rows.Count == 0 && headline.Text == "暂无空闲 GPU", "District selector.");
                            region.SelectedIndex = 0;

                            start.PerformClick();
                            Check(grid.Rows.Count == 0 && headline.Text == "监控已暂停", "Pause clears current stock.");
                            logout.PerformClick();
                            Check(store.Load() == null && account.Text == "未登录", "Logout clears the local session.");
                            loginButton.PerformClick();
                            Check(loginCalls == 1 && store.Load() == "fixture-token" && account.Text.Contains("已登录"),
                                "Direct login should immediately remember the validated session.");
                            onlyAvailable.Checked = false;
                            fixture.FailWest = true;
                            refresh.PerformClick();
                            await WaitUntil(() => refresh.Enabled && grid.Rows.Count == 2);
                            Check(headline.Text == "库存暂不可确认", "Do not report stale positive counts as available.");
                            model.SelectedItem = "CPU-close-HT";
                            Check(grid.Rows.Count == 1 && (string)grid.Rows[0].Cells[6].Value == "旧数据" &&
                                headline.Text == "库存暂不可确认", "Stale CPU availability must also be marked.");

                            fixture.DenyAuthorization = true;
                            start.PerformClick();
                            await WaitUntil(() => refresh.Enabled && start.Text == "开始监控");
                            Check(headline.Text == "库存暂不可确认", "Expired authorization shown in the window.");
                            Check(store.Load() == null && account.Text == "登录已过期",
                                "An expired login must be removed from local storage.");
                            fixture.DenyAuthorization = false;
                            fixture.FailWest = false;
                            start.PerformClick();
                            await WaitUntil(() => refresh.Enabled && start.Text == "暂停监控");
                            Check(loginCalls == 2 && store.Load() == "fixture-token",
                                "Starting after expiration should open direct login and resume monitoring.");
                            logout.PerformClick();
                            Check(start.Text == "开始监控" && store.Load() == null, "Logout stops monitoring.");
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }
                        finally
                        {
                            form.Close();
                        }
                    };
                    Application.Run(form);
                }
            }
            finally
            {
                store.Clear();
                if (Directory.Exists(directory))
                    Directory.Delete(directory);
            }
            if (failure != null)
                throw failure;
            Console.WriteLine("Window verification passed (login, hourly prices, price caps, alerts, lowest-price rental links).");
        }

        private static void ClickRentLink(DataGridView grid, int rowIndex)
        {
            MethodInfo click = typeof(DataGridView).GetMethod("OnCellContentClick",
                BindingFlags.Instance | BindingFlags.NonPublic);
            click.Invoke(grid, new object[]
            {
                new DataGridViewCellEventArgs(grid.Columns["rentLink"].Index, rowIndex)
            });
        }

        private static void VerifyEmbeddedLogin()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string directory = NewTestDirectory();
            bool requestSeen = false;
            var streams = new List<MemoryStream>();
            try
            {
                using (var form = new AutoDLLoginForm(directory, new MarketClient(new FixtureHandler())))
                using (var timeout = new System.Windows.Forms.Timer { Interval = 25000 })
                {
                    form.ShowInTaskbar = false;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-3000, -3000);
                    var browser = Find<WebView2>(form, "autoDlBrowser");
                    browser.CoreWebView2InitializationCompleted += delegate(object sender,
                        CoreWebView2InitializationCompletedEventArgs e)
                    {
                        if (!e.IsSuccess)
                            return;

                        CoreWebView2 web = browser.CoreWebView2;
                        web.AddWebResourceRequestedFilter("https://www.autodl.com/*",
                            CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
                        web.WebResourceRequested += delegate(object unused, CoreWebView2WebResourceRequestedEventArgs request)
                        {
                            string path = new Uri(request.Request.Uri).AbsolutePath;
                            string body = "";
                            string mime = "text/plain";
                            if (path == "/login")
                            {
                                body = "<!doctype html><script>" +
                                    "fetch('/api/v1/user/detail',{headers:{'Authorization':'fixture-token'}});" +
                                    "</script><p>Local login fixture</p>";
                                mime = "text/html";
                            }
                            else if (path == "/api/v1/user/detail")
                            {
                                requestSeen = request.Request.Headers.Contains("Authorization") &&
                                    request.Request.Headers.GetHeader("Authorization") == "fixture-token";
                                body = "{\"code\":\"Success\"}";
                                mime = "application/json";
                            }

                            var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
                            streams.Add(stream);
                            request.Response = web.Environment.CreateWebResourceResponse(stream, 200, "OK",
                                "Content-Type: " + mime + "; charset=utf-8");
                        };
                    };
                    timeout.Tick += delegate { timeout.Stop(); form.Close(); };
                    form.Shown += delegate { timeout.Start(); };
                    Application.Run(form);
                    Check(requestSeen, "The dedicated browser did not issue its simulated authenticated request.");
                    Check(form.Authorization == "fixture-token",
                        "The embedded browser must capture and validate its own AutoDL authorization automatically.");
                }
            }
            finally
            {
                foreach (MemoryStream stream in streams)
                    stream.Dispose();
                RemoveTestBrowserDirectory(directory);
            }
            Console.WriteLine("Embedded login verification passed (official-origin request capture and market validation).");
        }

        private static void VerifyLoginPage(string previewPath)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string directory = NewTestDirectory();
            Exception failure = null;
            try
            {
                using (var form = new AutoDLLoginForm(directory))
                {
                    form.ShowInTaskbar = false;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-3000, -3000);
                    var browser = Find<WebView2>(form, "autoDlBrowser");
                    form.Shown += async delegate
                    {
                        try
                        {
                            await WaitUntil(() => browser.CoreWebView2 != null, 25);
                            DateTime limit = DateTime.Now.AddSeconds(45);
                            bool ready = false;
                            while (!ready && DateTime.Now < limit)
                            {
                                string result = await browser.CoreWebView2.ExecuteScriptAsync(
                                    "({official: location.hostname === 'www.autodl.com', " +
                                    "phone: Array.from(document.querySelectorAll('input')).some(x => " +
                                    "(x.placeholder || '').includes('手机号') || x.type === 'tel' || x.autocomplete === 'tel'), " +
                                    "password: !!document.querySelector('input[type=password]') || " +
                                    "(document.body && document.body.innerText.includes('密码登录'))})");
                                var fields = new JavaScriptSerializer().DeserializeObject(result) as Dictionary<string, object>;
                                if (fields != null)
                                    ready = Equals(fields["official"], true) && Equals(fields["phone"], true) &&
                                        Equals(fields["password"], true);
                                if (!ready)
                                    await Task.Delay(500);
                            }
                            if (previewPath != null)
                            {
                                using (var stream = File.Create(previewPath))
                                    await browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,
                                        stream);
                            }
                            Check(ready, "The official AutoDL page did not expose phone and password login controls.");
                            Check(browser.CoreWebView2.Profile.IsInPrivateModeEnabled &&
                                !browser.CoreWebView2.Profile.IsPasswordAutosaveEnabled,
                                "The login browser must use a private profile with password autosave disabled.");
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }
                        finally
                        {
                            form.Close();
                        }
                    };
                    Application.Run(form);
                }
            }
            finally
            {
                RemoveTestBrowserDirectory(directory);
            }
            if (failure != null)
                throw failure;
            Console.WriteLine("Live login page verification passed (official phone and password controls, private browser).");
        }

        private static void VerifyRentalPage()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string directory = NewTestDirectory();
            try
            {
                var store = new RentalPresetStore(directory);
                VerifyOrderPage(directory, store.Load(), false);
                VerifyRentalSettings(store, directory);
                var restored = new RentalPresetStore(directory).Load();
                Check(restored.Description().Contains("PyTorch 2.1.2") && restored.Description().Contains("扩容 120 GB"),
                    "A new app instance must load the environment saved in the settings dialog.");
                VerifyOrderPage(directory, restored, true);
            }
            finally
            {
                RemoveTestBrowserDirectory(directory);
            }
            Console.WriteLine("Rental settings, image selection, per-host disk limits and manual confirmation passed.");
        }

        private static void VerifyRentalSettings(RentalPresetStore store, string directory)
        {
            Exception failure = null;
            using (var client = new MarketClient(new FixtureHandler()))
            using (var form = new RentalSettingsForm(store, client, "fixture-token", directory))
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-3000, -3000);
                var browser = Find<WebView2>(form, "settingsBrowser");
                form.Shown += async delegate
                {
                    try
                    {
                        await WaitUntil(() => browser.CoreWebView2 != null, 25);
                        DateTime limit = DateTime.Now.AddSeconds(12);
                        while (await browser.CoreWebView2.ExecuteScriptAsync(
                            "document.getElementById('catalogStatus')?.textContent.includes('已加载')") != "true")
                        {
                            Check(DateTime.Now < limit, "The settings page did not receive the base image list.");
                            await Task.Delay(100);
                        }
                        string result = await browser.CoreWebView2.ExecuteScriptAsync(
                            @"(() => {
                                const field = id => document.getElementById(id);
                                field('image').value = JSON.stringify(['PyTorch','2.1.2']);
                                field('image').dispatchEvent(new Event('change'));
                                field('cuda').value = '12.1';
                                field('expansion').value = '120';
                                if (!field('settings').checkValidity()) return false;
                                setTimeout(() => field('save').click(), 50);
                                return true;
                            })()");
                        Check(result == "true", "The settings form must accept a compatible image and disk size.");
                        await WaitUntil(() => form.IsDisposed || !form.Visible);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        form.Close();
                    }
                };
                Application.Run(form);
            }
            if (failure != null)
                throw failure;
        }

        private static void VerifyOrderPage(string directory, RentalPreset preset, bool custom)
        {
            byte[] fixture = File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tests", "rental-fixture.html"));
            var offer = new MachineOffer("fixture-machine", "fixture", "RTX 4090", "west-B", 1, 4, 1.4m);
            var streams = new List<MemoryStream>();
            Exception failure = null;
            bool requestedRental = false;
            bool orderSent = false;
            try
            {
                using (var form = new RentalPageForm(offer, "西北B区", "fixture-token", directory, preset))
                {
                    form.ShowInTaskbar = false;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-3000, -3000);
                    var browser = Find<WebView2>(form, "rentalBrowser");
                    browser.CoreWebView2InitializationCompleted += delegate(object sender,
                        CoreWebView2InitializationCompletedEventArgs e)
                    {
                        if (!e.IsSuccess)
                            return;
                        CoreWebView2 web = browser.CoreWebView2;
                        web.AddWebResourceRequestedFilter("https://www.autodl.com/*",
                            CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
                        web.WebResourceRequested += delegate(object unused, CoreWebView2WebResourceRequestedEventArgs request)
                        {
                            if (request.Request.Uri == offer.RentalUrl && request.Request.Method == "GET")
                                requestedRental = true;
                            if (request.Request.Method != "GET")
                                orderSent = true;

                            var stream = new MemoryStream(request.Request.Uri.StartsWith(offer.RentalUrl, StringComparison.Ordinal)
                                ? fixture : new byte[0]);
                            streams.Add(stream);
                            request.Response = web.Environment.CreateWebResourceResponse(stream, 200, "OK",
                                "Content-Type: text/html; charset=utf-8");
                        };
                    };
                    form.Shown += async delegate
                    {
                        try
                        {
                            await WaitUntil(() => browser.CoreWebView2 != null, 25);
                            await WaitUntil(() => requestedRental, 25);
                            bool restored = false;
                            DateTime limit = DateTime.Now.AddSeconds(15);
                            while (!restored && DateTime.Now < limit)
                            {
                                string value = await browser.CoreWebView2.ExecuteScriptAsync(
                                    "(()=>{try{return localStorage.getItem('token')==='fixture-token';}" +
                                    "catch(e){return false;}})()");
                                restored = value == "true";
                                if (!restored)
                                    await Task.Delay(100);
                            }
                            Check(restored, "The rental page should reuse the account session within the official browser.");
                            var status = Find<Label>(form, "rentalStatus");
                            await WaitUntil(() => status.Text.Contains("已预选"));
                            if (custom)
                            {
                                Check(await browser.CoreWebView2.ExecuteScriptAsync(
                                    "document.querySelector('.basic-image input').value === 'PyTorch / 2.1.2 / 3.10(ubuntu22.04) / 12.1' && " +
                                    "document.querySelector('.disk-size input').value === '120' && window.orderClicks === 0") == "true",
                                    "The rental page must use the saved image, CUDA and expansion.");
                                browser.CoreWebView2.Navigate(offer.RentalUrl + "?limit");
                                await WaitUntil(() => status.Text.Contains("主机上限 50 GB") && status.Text.Contains("目标 120 GB"));
                                Check(await browser.CoreWebView2.ExecuteScriptAsync(
                                    "document.querySelector('.disk-size input').value === '50' && window.orderClicks === 0") == "true",
                                    "Use the smaller live per-machine limit.");
                                browser.CoreWebView2.Navigate(offer.RentalUrl + "?minimum");
                                await WaitUntil(() => status.Text.Contains("150–500 GB"));
                                Check(await browser.CoreWebView2.ExecuteScriptAsync(
                                    "!document.querySelector('.disk-size') && window.orderClicks === 0") == "true",
                                    "Do not increase a paid expansion above the saved target to meet the machine minimum.");
                                browser.CoreWebView2.Navigate(offer.RentalUrl + "?unknown");
                                await WaitUntil(() => status.Text.Contains("无法自动设置扩容"));
                                Check(await browser.CoreWebView2.ExecuteScriptAsync(
                                    "!document.querySelector('.disk-size') && window.orderClicks === 0") == "true",
                                    "Do not guess an unknown capacity limit.");
                                browser.CoreWebView2.Navigate(offer.RentalUrl + "?off");
                                await WaitUntil(() => status.Text.Contains("已预选") && status.Text.Contains("扩容 120 GB"));
                                Check(await browser.CoreWebView2.ExecuteScriptAsync(
                                    "document.querySelector('.disk-size input').value === '120' && window.orderClicks === 0") == "true",
                                    "A smaller host must not change the saved size for the next rental.");
                            }
                            else
                            {
                                Check(await browser.CoreWebView2.ExecuteScriptAsync(
                                    "document.querySelector('[value=basicImage]').checked && " +
                                    "document.querySelector('.basic-image input').value === 'Miniconda / conda3 / 3.10(ubuntu22.04) / 11.8' && " +
                                    "document.querySelector('.needExpand').getAttribute('aria-checked') === 'false' && " +
                                    "!document.querySelector('.disk-size') && window.orderClicks === 0") == "true",
                                    "The default image must still turn off disk expansion.");
                            }
                            browser.CoreWebView2.Navigate(offer.RentalUrl + "?missing");
                            await WaitUntil(() => status.Text.Contains("暂无指定镜像"));
                            Check(await browser.CoreWebView2.ExecuteScriptAsync(
                                "document.querySelector('.basic-image input').value === '' && window.orderClicks === 0") == "true",
                                "An unavailable image must never select an incompatible CUDA or Ubuntu version.");
                            Check(!orderSent, "Opening the rental page must not submit a purchase.");
                            Check(!offer.RentalUrl.Contains("fixture-token"), "The authorization must not be placed in the URL.");
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }
                        finally
                        {
                            form.Close();
                        }
                    };
                    Application.Run(form);
                }
            }
            finally
            {
                foreach (MemoryStream stream in streams)
                    stream.Dispose();
            }
            if (failure != null)
                throw failure;
        }

        private static void RemoveTestBrowserDirectory(string directory)
        {
            string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            string target = Path.GetFullPath(directory);
            if (!target.StartsWith(temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(target).StartsWith("AutoDLVerify-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected test profile path.");

            try
            {
                if (Directory.Exists(target))
                    Directory.Delete(target, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static T Find<T>(Control root, string name) where T : Control
        {
            return root.Controls.Find(name, true).OfType<T>().Single();
        }

        private static async Task WaitUntil(Func<bool> condition, int seconds = 10)
        {
            DateTime limit = DateTime.Now.AddSeconds(seconds);
            while (!condition() && DateTime.Now < limit)
                await Task.Delay(30);
            Check(condition(), "Timed out waiting for the window to update.");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new Exception(message);
        }

        private sealed class FixtureHandler : HttpMessageHandler
        {
            public int WestIdle;
            public int WestCpuIdle;
            public int WestCheapPrice = 1600;
            public int MachinePageRequests;
            public bool FailWest;
            public bool FailQuoteWest;
            public bool InvalidStock;
            public bool DenyAuthorization;
            public bool RateLimited;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                string path = request.RequestUri.AbsolutePath;
                IEnumerable<string> authorization;
                bool hasAuthorization = request.Headers.TryGetValues("Authorization", out authorization);
                if (path.EndsWith("/region/list"))
                {
                    Check(!hasAuthorization, "Catalog requests must not contain the credential.");
                    return Ok(@"[
                      {""region_sign"":""west-B"",""region_name"":""西北B区"",""data_center"":""westDC3"",""visible"":""all"",""used_for"":""all""},
                      {""region_sign"":""west-C"",""region_name"":""西北B区"",""data_center"":""westDC3"",""visible"":""all"",""used_for"":""all""},
                      {""region_sign"":""bj-B1"",""region_name"":""北京B区"",""data_center"":""beijingDC2"",""visible"":""all"",""used_for"":""all""},
                      {""region_sign"":""cq-A1"",""region_name"":""重庆A区"",""data_center"":""chongqingDC1"",""visible"":""all"",""used_for"":""all""},
                      {""region_sign"":""west-X"",""region_name"":""企业区"",""data_center"":""westDC2"",""visible"":""enterprise"",""used_for"":""all""}]");
                }
                if (path.EndsWith("/machine/gpu_type"))
                {
                    Check(!hasAuthorization, "Catalog requests must not contain the credential.");
                    return Ok(@"[
                      {""gpu_name"":""RTX 4090"",""gpu_memory"":25769803776},
                      {""gpu_name"":""RTX 4090 D"",""gpu_memory"":25769803776},
                      {""gpu_name"":""RTX 5090"",""gpu_memory"":34359738368},
                      {""gpu_name"":""A100-SXM4-80GB"",""gpu_memory"":85899345920},
                      {""gpu_name"":""CPU"",""gpu_memory"":0},
                      {""gpu_name"":""CPU-close-HT"",""gpu_memory"":1073741824}]");
                }

                Check(hasAuthorization && authorization.Single() == "fixture-token", "Market authorization header.");
                if (DenyAuthorization)
                    return Json(@"{""code"":""AuthorizeFailed"",""data"":null,""msg"":""登录超时，请重新登录""}");
                if (RateLimited)
                    return new HttpResponseMessage((HttpStatusCode)429);
                if (path.EndsWith("/user/member/detail") && request.Method == HttpMethod.Get)
                    return Ok(@"{""member_level"":""member_level_2""}");
                if (path.EndsWith("/image/all"))
                {
                    Check(request.Method == HttpMethod.Post, "Base images query method.");
                    var filters = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
                        await request.Content.ReadAsStringAsync());
                    Check(((object[])filters["cpu_arch"]).Length == 0 && ((object[])filters["chip_corp"]).Length == 0,
                        "The image catalog should be available before choosing a host.");
                    return Ok(@"[{""label"":""PyTorch"",""children"":[{""label"":""2.1.2"",""children"":[
                        {""label"":""3.10(ubuntu22.04)"",""children"":[{""label"":""11.8""},{""label"":""12.1""}]}]}]}]");
                }

                Check(request.Method == HttpMethod.Post && (path.EndsWith("/machine/region/gpu_type") ||
                    path.EndsWith("/user/machine/list")), "Only read-only market API queries are allowed.");
                string body = await request.Content.ReadAsStringAsync();
                var payload = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(body);
                var signs = ((object[])payload["region_sign_list"]).Cast<string>().ToArray();
                if (path.EndsWith("/user/machine/list"))
                    return MachineList(payload, signs);

                if (InvalidStock)
                    return Ok(@"[{""RTX 4090"":{""total_gpu_num"":10}}]");
                if (signs[0] == "west-B")
                {
                    Check(signs.SequenceEqual(new[] { "west-B", "west-C" }), "West district signs.");
                    if (FailWest)
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    return Ok(@"[
                      {""RTX 4090"":{""idle_gpu_num"":" + WestIdle + @",""total_gpu_num"":10}},
                      {""RTX 4090 D"":{""idle_gpu_num"":1,""total_gpu_num"":6}},
                      {""RTX 5090"":{""idle_gpu_num"":0,""total_gpu_num"":2}},
                      {""CPU-close-HT"":{""idle_gpu_num"":" + WestCpuIdle + @",""total_gpu_num"":20}}]");
                }
                if (signs[0] == "bj-B1")
                    return Ok(@"[
                      {""RTX 4090"":{""idle_gpu_num"":0,""total_gpu_num"":7}},
                      {""RTX 5090"":{""idle_gpu_num"":2,""total_gpu_num"":8}},
                      {""A100-SXM4-80GB"":{""idle_gpu_num"":0,""total_gpu_num"":4}}]");
                return Ok(@"[
                  {""A100-SXM4-80GB"":{""idle_gpu_num"":1,""total_gpu_num"":4}},
                  {""Future GPU"":{""idle_gpu_num"":2,""total_gpu_num"":3}},
                  {""CPU"":{""idle_gpu_num"":99,""total_gpu_num"":100}}]");
            }

            private HttpResponseMessage MachineList(Dictionary<string, object> payload, string[] signs)
            {
                MachinePageRequests++;
                Check((string)payload["charge_type"] == "payg" && Convert.ToInt32(payload["gpu_idle_num"]) == 1,
                    "Request only currently available pay-as-you-go machines.");
                var requested = new HashSet<string>(((object[])payload["gpu_type_name"]).Cast<string>());
                var machines = new List<Dictionary<string, object>>();
                if (signs[0] == "west-B")
                {
                    if (FailQuoteWest)
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    machines.Add(Machine("west-d", "RTX 4090 D", "west-B", 1, 6, 1700));
                    var offline = Machine("west-offline", "RTX 4090 D", "west-B", 2, 2, 50);
                    offline["on_line"] = 3;
                    machines.Add(offline);
                    var full = Machine("west-full", "RTX 4090 D", "west-C", 2, 2, 100);
                    full["binding_instance_num"] = full["max_instance_num"];
                    machines.Add(full);
                    if (WestIdle > 0)
                    {
                        machines.Add(Machine("west-cheap", "RTX 4090", "west-B", 1, 5, WestCheapPrice));
                        if (WestIdle > 1)
                            machines.Add(Machine("west-expensive", "RTX 4090", "west-C", WestIdle - 1, 5, 2100));
                    }
                    if (WestCpuIdle > 0)
                        machines.Add(Machine("west-cpu", "CPU-close-HT", "west-C", WestCpuIdle, 20, 500));
                }
                else if (signs[0] == "bj-B1")
                {
                    machines.Add(Machine("bj-5090a", "RTX 5090", "bj-B1", 1, 4, 2200));
                    machines.Add(Machine("bj-5090b", "RTX 5090", "bj-B1", 1, 4, 3000));
                }
                else
                {
                    machines.Add(Machine("cpu-cheap", "CPU", "cq-A1", 40, 40, 400));
                    machines.Add(Machine("cpu-expensive", "CPU", "cq-A1", 59, 60, 650));
                    machines[0]["max_data_disk_expand_size"] = 300L * (1L << 30) + 4096;
                    machines[1]["max_data_disk_expand_size"] = 0;
                    var future = Machine("future", "Future GPU", "cq-A1", 2, 3, 950);
                    future.Remove("machine_sku_info");
                    future["payg_price"] = 950;
                    machines.Add(future);
                    machines.Add(Machine("a100", "A100-SXM4-80GB", "cq-A1", 1, 4, 4500));
                }

                machines = machines.Where(machine => requested.Contains((string)machine["gpu_name"])).ToList();
                const int pageSize = 2;
                int page = Convert.ToInt32(payload["page_index"]);
                var response = new Dictionary<string, object>
                {
                    { "list", machines.Skip((page - 1) * pageSize).Take(pageSize).ToArray() },
                    { "page_size", pageSize },
                    { "page_index", page },
                    { "result_total", machines.Count }
                };
                return Ok(new JavaScriptSerializer().Serialize(response));
            }

            private static Dictionary<string, object> Machine(string id, string model, string sign,
                int idle, int total, int memberPrice)
            {
                int normalPrice = memberPrice + 100;
                return new Dictionary<string, object>
                {
                    { "machine_id", id },
                    { "machine_alias", id },
                    { "region_sign", sign },
                    { "gpu_name", model },
                    { "gpu_idle_num", idle },
                    { "gpu_number", total },
                    { "on_line", 1 },
                    { "max_instance_num", 8 },
                    { "binding_instance_num", 0 },
                    { "machine_sku_info", new object[]
                        {
                            new Dictionary<string, object>
                            {
                                { "current_price", normalPrice },
                                { "level_config", new object[]
                                    {
                                        new Dictionary<string, object>
                                        {
                                            { "level_name", "normal_user" }, { "discounted_price", normalPrice }
                                        },
                                        new Dictionary<string, object>
                                        {
                                            { "level_name", "member_user" }, { "discounted_price", memberPrice }
                                        }
                                    }
                                }
                            }
                        }
                    }
                };
            }

            private static HttpResponseMessage Ok(string data)
            {
                return Json(@"{""code"":""Success"",""data"":" + data + @",""msg"":""""}");
            }

            private static HttpResponseMessage Json(string body)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
