using Microsoft.Playwright;
using System.ComponentModel;
using CookieContainer = System.Net.CookieContainer;
using HttpStatusCode = System.Net.HttpStatusCode;
using System.Runtime.InteropServices;
using System.Text;
using TaxZone.Infrastructure;
using TaxZone.DTO;

namespace TaxZone.Services
{
    internal static class TaxBrowserWindow
    {
        private static readonly SemaphoreSlim BrowserLock = new(1, 1);
        private static IPlaywright? _playwright;
        private static IBrowser? _browser;
        private static IBrowserContext? _browserContext;
        private static IPage? _browserPage;
        private static bool _browserHeadless;
        private static string? _browserUrl;
        private static Cookie[]? _fastLoginCookies;

        public static async Task<string> GetCookieAsync(string usuario, string senha, bool headless)
        {
            await BrowserLock.WaitAsync();
            try
            {
                await CloseBrowserSessionAsync();
                try
                {
                    await CreateBrowserSessionAsync(headless);
                    string cookie = await LoginAsync(_browserContext!, usuario, senha);
                    _browserUrl = "https://www.onesourcetax.com/platform/home";
                    await _browserContext!.UnrouteAsync("**/*");
                    if (!headless)
                        await SetVisibleAsync(_browser!, false);
                    return cookie;
                }
                catch
                {
                    await CloseBrowserSessionAsync();
                    throw;
                }
            }
            finally
            {
                BrowserLock.Release();
            }
        }

        public static async Task<string> GetCookieRapidoAsync(string usuario, string senha, IProgress<Progresso>? progresso = null)
        {
            await BrowserLock.WaitAsync();
            try
            {
                progresso?.Report(new Progresso("Autenticando no Tax...", 10));
                var session = await TaxFastLogin.AuthenticateAsync(usuario, senha);
                progresso?.Report(new Progresso("Validando a sessão do Tax One...", 50));
                try
                {
                    await TaxFastLogin.ValidateSessionAsync(session);
                }
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.InternalServerError
                    or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    Logger.Log("LoginTax", $"Validação HTTP falhou ({(int)ex.StatusCode.Value}); inicializando o produto no navegador com a mesma sessão.");
                    progresso?.Report(new Progresso("Inicializando o Tax One no navegador oculto...", 65));
                    session = await InitializeProductSessionAsync(session);
                    await TaxFastLogin.ValidateSessionAsync(session);
                }

                await CloseBrowserSessionAsync();
                _fastLoginCookies = ToBrowserCookies(session);
                progresso?.Report(new Progresso("Sessão do Tax One validada.", 100));
                return session.GetCookieHeader(new Uri("https://www.onesourcetax.com/amer1/oms-taxone-11/ws/"));
            }
            finally
            {
                BrowserLock.Release();
            }
        }

        private static Cookie[] ToBrowserCookies(CookieContainer session)
            => session.GetAllCookies().Cast<System.Net.Cookie>()
                .Select(cookie => new Cookie
                {
                    Name = cookie.Name,
                    Value = cookie.Value,
                    Domain = cookie.Domain,
                    Path = cookie.Path,
                    Secure = cookie.Secure,
                    HttpOnly = cookie.HttpOnly,
                    Expires = cookie.Expires == DateTime.MinValue
                        ? -1
                        : (float)new DateTimeOffset(cookie.Expires.ToUniversalTime()).ToUnixTimeSeconds()
                }).ToArray();

        private static async Task<CookieContainer> InitializeProductSessionAsync(CookieContainer session)
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new()
            {
                Channel = "msedge",
                Headless = true
            });
            var context = await browser.NewContextAsync();
            await context.AddCookiesAsync(ToBrowserCookies(session));
            var page = await context.NewPageAsync();
            page.SetDefaultTimeout(60000);
            await OpenProductAsync(page);

            var result = new CookieContainer();
            foreach (var cookie in await context.CookiesAsync())
            {
                var value = new System.Net.Cookie(cookie.Name, cookie.Value, cookie.Path, cookie.Domain)
                {
                    Secure = cookie.Secure,
                    HttpOnly = cookie.HttpOnly
                };
                if (cookie.Expires > 0)
                    value.Expires = DateTimeOffset.FromUnixTimeSeconds((long)cookie.Expires).UtcDateTime;
                result.Add(value);
            }
            return result;
        }

        public static async Task OpenAsync()
        {
            await BrowserLock.WaitAsync();
            try
            {
                if (_fastLoginCookies != null && (_browser?.IsConnected != true || _browserContext == null))
                {
                    var cookies = _fastLoginCookies;
                    await CloseBrowserSessionAsync();
                    try
                    {
                        await CreateBrowserSessionAsync(false);
                        await _browserContext!.AddCookiesAsync(cookies);
                        _browserUrl = "https://www.onesourcetax.com/platform/home";
                        _fastLoginCookies = cookies;
                    }
                    catch
                    {
                        await CloseBrowserSessionAsync();
                        _fastLoginCookies = cookies;
                        throw;
                    }
                }

                if (_browser?.IsConnected != true || _browserContext == null || _browserUrl == null)
                    throw new InvalidOperationException("Faça login pelo botão Login antes de abrir o Tax. Se o navegador foi fechado, faça login novamente.");

                if (_browserHeadless)
                {
                    string storageState = await _browserContext.StorageStateAsync();
                    string url = _browserUrl;
                    await CloseBrowserSessionAsync();
                    try
                    {
                        await CreateBrowserSessionAsync(false, storageState);
                        _browserUrl = url;
                    }
                    catch
                    {
                        await CloseBrowserSessionAsync();
                        throw;
                    }
                }

                if (_browserPage == null || _browserPage.IsClosed)
                    _browserPage = await _browserContext!.NewPageAsync();

                await _browserPage.GotoAsync(_browserUrl, new()
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded
                });
                await SetVisibleAsync(_browser!, true);
                await _browserPage.BringToFrontAsync();
                _fastLoginCookies = null;
            }
            finally
            {
                BrowserLock.Release();
            }
        }

        private static async Task CreateBrowserSessionAsync(bool headless, string? storageState = null)
        {
            var uiContext = SynchronizationContext.Current
                ?? throw new InvalidOperationException("Abra o navegador do Tax pela interface do aplicativo.");

            _playwright = await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new()
            {
                Channel = "msedge",
                Headless = headless
            });
            _browserContext = await _browser.NewContextAsync(new()
            {
                StorageState = storageState,
                ViewportSize = ViewportSize.NoViewport,
                AcceptDownloads = true
            });
            _browserContext.Page += (_, page) =>
                page.Download += (_, download) =>
                    uiContext.Post(async _ => await SaveBrowserDownloadAsync(download), null);
            _browserHeadless = headless;
        }

        private static async Task SaveBrowserDownloadAsync(IDownload download)
        {
            try
            {
                using var dialog = new SaveFileDialog
                {
                    Title = "Salvar download do Tax",
                    FileName = Path.GetFileName(download.SuggestedFilename),
                    InitialDirectory = Config.DiretorioPadraoSaida,
                    Filter = "Todos os arquivos (*.*)|*.*",
                    OverwritePrompt = true
                };

                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    await download.CancelAsync();
                    return;
                }

                await download.SaveAsAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Erro no download do Tax", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static async Task CloseBrowserSessionAsync()
        {
            try
            {
                if (_browser != null)
                    await _browser.CloseAsync();
            }
            finally
            {
                Dispose();
            }
        }

        public static void Dispose()
        {
            _playwright?.Dispose();
            _playwright = null;
            _browser = null;
            _browserContext = null;
            _browserPage = null;
            _browserUrl = null;
            _browserHeadless = false;
            _fastLoginCookies = null;
        }

        private static async Task<string> LoginAsync(IBrowserContext context, string usuario, string senha)
        {
            const string url = "https://www.onesourcetax.com/auth/signin?OSTarget=https:%2F%2Fwww.onesourcetax.com";

            await context.RouteAsync("**/*", async route =>
            {
                var resourceType = route.Request.ResourceType;
                if (resourceType is "image" or "font" or "media")
                {
                    await route.AbortAsync();
                    return;
                }

                await route.ContinueAsync();
            });

            var page = await context.NewPageAsync();
            _browserPage = page;
            page.SetDefaultTimeout(60000);

            await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.NetworkIdle });
            await page.GetByRole(AriaRole.Button, new() { Name = "Thomson Reuters sign-in" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "E-mail" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "E-mail" }).FillAsync(usuario);
            await page.GetByRole(AriaRole.Textbox, new() { Name = "E-mail" }).PressAsync("Enter");
            await page.GetByRole(AriaRole.Button, new() { Name = "Entrar" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "Senha" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "Senha" }).FillAsync(senha);
            await page.GetByRole(AriaRole.Button, new() { Name = "Entrar" }).ClickAsync();
            await OpenProductAsync(page);

            var cookies = await context.CookiesAsync();
            return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
        }

        private static async Task OpenProductAsync(IPage page)
        {
            await page.GotoAsync("https://www.onesourcetax.com/platform/home",
                new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            await page.GetByRole(AriaRole.Button, new() { Name = "Open TAX ONE" }).ClickAsync();
            await page.GetByRole(AriaRole.Gridcell, new() { Name = "-EMR" }).ClickAsync();
            await page.FrameLocator("#iframe-app-container")
                .Locator("input[aria-label=\"Select Here\"]:visible")
                .First
                .WaitForAsync(new()
                {
                    State = WaitForSelectorState.Visible,
                    Timeout = 60000
                });
        }

        private static async Task SetVisibleAsync(IBrowser browser, bool visible)
        {
            var session = await browser.NewBrowserCDPSessionAsync();
            int processId;
            try
            {
                var result = await session.SendAsync("SystemInfo.getProcessInfo");
                if (result == null)
                    throw new InvalidOperationException("Não foi possível identificar o processo do navegador do Tax.");

                processId = result.Value.GetProperty("processInfo")
                    .EnumerateArray()
                    .Single(process => process.GetProperty("type").GetString() == "browser")
                    .GetProperty("id").GetInt32();
            }
            finally
            {
                await session.DetachAsync();
            }

            var windows = new List<nint>();
            int? windowError = null;
            if (!EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out uint windowProcessId);
                if (windowProcessId == processId)
                {
                    var className = new StringBuilder(256);
                    if (GetClassName(window, className, className.Capacity) == 0)
                    {
                        windowError = Marshal.GetLastWin32Error();
                        return false;
                    }

                    if (className.ToString() == "Chrome_WidgetWin_1")
                        windows.Add(window);
                }
                return true;
            }, nint.Zero))
                throw new Win32Exception(windowError ?? Marshal.GetLastWin32Error());

            if (windows.Count == 0)
                throw new InvalidOperationException("A janela do navegador do Tax não foi encontrada.");

            foreach (nint window in windows)
            {
                // ShowWindow returns the previous visibility, not whether the operation succeeded.
                ShowWindow(window, visible ? 9 : 0);
                if (IsWindowVisible(window) != visible)
                    throw new InvalidOperationException(visible
                        ? "Não foi possível exibir o navegador do Tax."
                        : "Não foi possível ocultar o navegador do Tax.");
            }
        }

        private delegate bool EnumWindowsCallback(nint window, nint parameter);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassName(nint window, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(nint window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(nint window);
    }
}
