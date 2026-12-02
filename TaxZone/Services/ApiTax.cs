using Microsoft.Playwright;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TaxZone.DTO;
using TaxZone.Infrastructure;

namespace TaxZone.Services
{
    public class ApiTax
    {
        public static List<TaxContext> contextos = new();

        private static readonly HttpClient _client = new HttpClient();
        private static readonly SemaphoreSlim _browserLock = new(1, 1);
        private static IPlaywright? _playwright;
        private static IBrowser? _browser;
        private static IBrowserContext? _browserContext;
        private static IPage? _browserPage;
        private static bool _browserHeadless;
        private static string? _browserUrl;
        private static Cookie[]? _fastLoginCookies;


        public static TaxContext GetContext(string empresa)
        {
            TaxContext? context = contextos.FirstOrDefault(x => x.Empresa == empresa);

            if (context == null)
            {
                context = new TaxContext { Empresa = empresa };
                contextos.Add(context);
            }
            return context;
        }

        public static void ResetContext()
            => contextos.Clear();
        

        public static async Task<string> GetCookie(string usuario,string senha,bool headless = false)
        {
            await _browserLock.WaitAsync();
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
                        await TaxBrowserWindow.SetVisibleAsync(_browser!, false);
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
                _browserLock.Release();
            }
        }

        public static async Task<string> GetCookieRapido(string usuario, string senha)
        {
            await _browserLock.WaitAsync();
            try
            {
                var session = await TaxFastLogin.LoginAsync(usuario, senha);
                var browserCookies = session.GetAllCookies().Cast<System.Net.Cookie>()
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

                await CloseBrowserSessionAsync();
                _fastLoginCookies = browserCookies;
                return session.GetCookieHeader(new Uri("https://www.onesourcetax.com/amer1/oms-taxone-11/ws/"));
            }
            finally
            {
                _browserLock.Release();
            }
        }

        public static async Task OpenTaxBrowserAsync()
        {
            await _browserLock.WaitAsync();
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
                await TaxBrowserWindow.SetVisibleAsync(_browser!, true);
                await _browserPage.BringToFrontAsync();
                _fastLoginCookies = null;
            }
            finally
            {
                _browserLock.Release();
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
                DisposeBrowserSession();
            }
        }

        public static void DisposeBrowserSession()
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
           
            // Bloqueia recursos que não são necessários para login/navegação
            await context.RouteAsync("**/*", async route =>
            {
                var request = route.Request;
                var resourceType = request.ResourceType;

                if (resourceType is "image"
                    or "font"
                    or "media")
                {
                    await route.AbortAsync();
                    return;
                }

                await route.ContinueAsync();
            });

            var page = await context.NewPageAsync();
            _browserPage = page;


            // Aumente/diminua conforme o comportamento do site
            page.SetDefaultTimeout(60000);

            await page.GotoAsync(url, new()
            {
                //WaitUntil = WaitUntilState.DOMContentLoaded
                WaitUntil = WaitUntilState.NetworkIdle
            });

            await page.GetByRole(AriaRole.Button, new() { Name = "Thomson Reuters sign-in" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "E-mail" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "E-mail" }).FillAsync(usuario);
            await page.GetByRole(AriaRole.Textbox, new() { Name = "E-mail" }).PressAsync("Enter");
            await page.GetByRole(AriaRole.Button, new() { Name = "Entrar" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "Senha" }).ClickAsync();
            await page.GetByRole(AriaRole.Textbox, new() { Name = "Senha" }).FillAsync(senha);
            await page.GetByRole(AriaRole.Button, new() { Name = "Entrar" }).ClickAsync();
            await page.GotoAsync("https://www.onesourcetax.com/platform/home",
                new()
                {
                    //WaitUntil = WaitUntilState.NetworkIdle
                    WaitUntil = WaitUntilState.DOMContentLoaded
                });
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
           
            var cookies = await context.CookiesAsync();

            return string.Join(
                "; ",
                cookies.Select(c => $"{c.Name}={c.Value}")
            );
        }

        public static async Task<bool> RenewCookie()
        {
            try
            {
                string url = "https://www.onesourcetax.com/amer1/home-security/api/security/v1/sessions/renew";
                using var request = new HttpRequestMessage(HttpMethod.Put, url);

                AddHeaders(request, "EMR");

                var response = await _client.SendAsync(request);

                response.EnsureSuccessStatusCode();

                var content = await response.Content.ReadAsStringAsync();

                if(content == "false") 
                    MessageBox.Show("Erro na renovação dos cookies", "Erro na renovação dos cookies", MessageBoxButtons.OK, MessageBoxIcon.Error);

                return content == "true";
            }
            catch(Exception ex) 
            {
                MessageBox.Show(ex.Message, "Erro na renovação dos cookies", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
        public static void AddHeaders(HttpRequestMessage request, string empresa)
        {
            request.Headers.Add("Cookie", Config.Cookie);
            AddTaxHeaders(request, empresa);
        }

        internal static void AddTaxHeaders(HttpRequestMessage request, string empresa)
        {
            request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            request.Headers.Add("Accept", "application/json, text/plain, */*");
            request.Headers.Add("x-taxautomation-tenant", Empresa.GetUsuarioTaxAutomation(empresa));
            request.Headers.Add("x-taxautomation-user", "Energisa.ips10");
            request.Headers.Add("x-lonestar-product-firmid", Empresa.GetEmpresaTax(empresa));
            request.Headers.Add("X-LoneStar-IsCMEnabled", "true");
            request.Headers.Add("Origin", "https://www.onesourcetax.com");
            
        }

        private static async Task<JsonNode> PostAsync(string empresa, string url, string? json = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);

            AddHeaders(request, empresa);

            if (json != null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _client.SendAsync(request);

            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync();
            
            if(string.IsNullOrEmpty(content))
                return "{}";

            return JsonNode.Parse(content)!;
        }

        private static async Task PostAsyncNoResponse(string empresa, string url, string? json = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);

            AddHeaders(request, empresa);

            if (json != null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _client.SendAsync(request);

            response.EnsureSuccessStatusCode();
        }

        private static JsonArray CreateMultiOperationArgument(string url, string payload, string? viewId)
        {
            int endpointStart = url.IndexOf("/ws/", StringComparison.Ordinal);
            if (endpointStart < 0)
                throw new ArgumentException("A URL não contém o caminho /ws/.", nameof(url));

            var request = JsonNode.Parse(payload) as JsonObject
                ?? throw new JsonException("O payload da operação não é um objeto JSON.");
            request.Remove("storageID");

            return new JsonArray(
                JsonValue.Create(url[(endpointStart + 4)..]),
                JsonValue.Create(request.ToJsonString()),
                JsonValue.Create(viewId),
                JsonValue.Create("safil"));
        }

        public static async Task BaixarArquivoAsync(string empresa, string url, string caminhoArquivo)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);

            AddHeaders(request, empresa);

            using HttpResponseMessage response = await _client.SendAsync(request);
            response.EnsureSuccessStatusCode();

            byte[] bytes = await response.Content.ReadAsByteArrayAsync();

            await File.WriteAllBytesAsync(caminhoArquivo, bytes);
        }

        private static string? LocalizarDataManagerId(JsonArray metadata, string titulo)
        {
            int indice = metadata
                .Select((item, index) => new { Item = item, Index = index })
                .FirstOrDefault(x =>
                    string.Equals(
                        x.Item?["text"]?.GetValue<string>(),
                        titulo,
                        StringComparison.OrdinalIgnoreCase))
                ?.Index ?? -1;

            if (indice < 0)
                return null;

            return metadata
                .Skip(indice + 1)
                .Select(x => x?["UniqueID"]?.GetValue<string>())
                .FirstOrDefault(x => x?.StartsWith(
                    "group1#",
                    StringComparison.Ordinal) == true)
                ?.Split('#')
                .LastOrDefault();
        }

        #region TAX AUTOMATION
        public static async Task<TaxApiResponse> ProgramarTaxAutomation(string empresa)
        {
            int index_fluxo = Empresa.GetIndexFluxoTaxAutomation(empresa);

            string url = $"https://www.onesourcetax.com/amer1/oms-mastersaf-taxautomation-11/fluxos/{index_fluxo}/executar";

            var request = new HttpRequestMessage(HttpMethod.Put, url);

            try
            {
                if (string.IsNullOrEmpty(Config.Cookie))
                    throw new ArgumentException("Cookie não encontrado!");

                AddHeaders(request, empresa);

                HttpResponseMessage response = await _client.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    string respostaTexto = await response.Content.ReadAsStringAsync();
                    return new TaxApiResponse(true, $"{empresa} - Job programado com sucesso", empresa);

                }
                else
                {
                    return new TaxApiResponse(true, $"Erro na requisição: {response.StatusCode} - {response.ReasonPhrase}", empresa);
                }
            }
            catch (Exception ex)
            {
                return new TaxApiResponse(false, $"Falha ao executar HTTP POST: {ex.Message}", empresa);
            }
        }

        public static async Task<TaxApiResponse> VerificarStatusExecucao(string empresa)
        {
            int index_fluxo = Empresa.GetIndexFluxoTaxAutomation(empresa);

            string url = $"https://www.onesourcetax.com/amer1/oms-mastersaf-taxautomation-11/fluxos/{index_fluxo}/execucoes?pagina=0&tamanhoPagina=3";

            var request = new HttpRequestMessage(HttpMethod.Get, url);

            try
            {
                if (string.IsNullOrEmpty(Config.Cookie))
                    throw new ArgumentException("Cookie não encontrado!");

                AddHeaders(request, empresa);

                HttpResponseMessage response = await _client.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {

                    string json = await response.Content.ReadAsStringAsync();

                    JsonNode root = JsonNode.Parse(json)!;

                    var fluxoMaisRecente = root["content"]!
                        .AsArray()
                        .OrderByDescending(x => DateTime.Parse(x!["dataAgendamento"]!.ToString()))
                        .FirstOrDefault();

                    if (fluxoMaisRecente == null)
                        return new TaxApiResponse(false, "Última execução não encontrada.", empresa);
                    
                        

                    var execucoes = fluxoMaisRecente["execucoes"]!.AsArray();

                    bool todasConcluidas = execucoes.All(execucao =>
                        execucao!["status"]?.ToString() == "COMPLETED");

                    if(todasConcluidas)
                        return new TaxApiResponse(true, "Última execução concluída com sucesso!", empresa);
                    else
                        return new TaxApiResponse(true, "A última execução ainda não foi concluída. Verifique novamente mais tarde.", empresa);

                }
                else
                {
                    return new TaxApiResponse(false, $"Erro na requisição: {response.StatusCode} - {response.ReasonPhrase}", empresa);
                }
            }
            catch (Exception ex)
            {
                return new TaxApiResponse(false, $"Falha ao executar HTTP POST: {ex.Message}", empresa);
            }
        }

        #endregion

        #region COMUM
        public static async Task ObterStorageId(TaxContext context)
        {
            context.TelaAtual = null;

            try
            {
                string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/configuration/storageID";

                string json_content = "{\"storageID\":\"\"}";

                var root = await PostAsync(context.Empresa, url, json_content);

                context.StorageId = root["storageID"].ToString();

                if(string.IsNullOrEmpty(context.StorageId))
                    throw new Exception("Erro ao obter storageId");

            }
            catch(Exception ex)
            {
                throw new Exception($"Falha ao obter storageId:\n{ex.Message}", ex);
            }
            
        }

        public static async Task SelecionaEmpresaEModulo(TaxContext context, string modulo)
        {
            context.TelaAtual = null;
            try
            {
                //Modulos: "PROCESSOS CUSTOMIZADOS", "JOB SERVIDOR"
                //configuration/empEstabConfig
                string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/configuration/empEstabConfig";

                string json_content = $$"""
                    {   "empresa":"{{Empresa.GetCodEmpresa(context.Empresa).ToString("000")}}",
                        "client":"{{Empresa.GetEmpresaTax(context.Empresa)}}",
                        "estabelecimento":"",
                        "codModLicParameter":"{{modulo}}",
                        "storageID":"{{context.StorageId}}"}
                    """;

                await PostAsyncNoResponse(context.Empresa, url, json_content);

                //Abrir módulo
                //safcp/safcpsafcpopen
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp/safcp/safcpsafcpopen";

                json_content = $$"""
                    { "storageID":"{{context.StorageId}}"}
                    """;

                var root = await PostAsync(context.Empresa, url, json_content);

                context.StorageId = root["storageID"].ToString();

                string? mensagemErro = root["Commands"]?
                    .AsArray()
                    .Select(c => c?["parameters"]?["text"]?.GetValue<string>())
                    .LastOrDefault(t => !string.IsNullOrEmpty(t));

                if (!string.IsNullOrEmpty(mensagemErro))
                    throw new Exception($"Erro ao selecionar empresa e módulo: {mensagemErro}");

                context.Modulo = modulo;


            }
            catch (Exception ex)
            {
                throw new Exception($"Erro ao selecionar empresa e módulo. {ex.Message}", ex);
            }
        }

        #endregion

        #region PROCESSOS CUSTOMIZADOS
        public static async Task AbrirTelaProcessosCustomizados(TaxContext context)
        {
            context.TelaAtual = null;
            context.AbaProcessosAtual = null;
            context.IdGridProcessos = null;
            context.IdBotaoListarProcessos = null;

            try
            {
                //Abrir tela de processos customizados
                //safcp/m_processoscustomizadosclicked
                string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp1/m_mdi_safcp_taxbr/m_processoscustomizadosclicked";

                string json_content = $$$"""
                    {   "vm":"a",
                        "menuPath":"Processos Customizados > Execução dos Processos Customizados",
                        "moduleExe":"safcp","commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}}],
                        "storageID":"{{{context.StorageId}}}"}
                    """;

                var root = await PostAsync(context.Empresa, url, json_content);

                context.NewViews = root["VD"]?["NewViews"]?[0]?.GetValue<string>();

                if (string.IsNullOrEmpty(context.NewViews))
                    throw new Exception("Erro ao obter NewViews 'm_processoscustomizadosclicked'");


                //safcp2w_processos_customizadosdw_sheetclicked
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_processos_customizados/safcp2w_processos_customizadosdw_sheetclicked";

                json_content = $$$"""
                    {"vm":"{{{context.NewViews}}}","menuPath":"Processos Customizados > Execução dos Processos Customizados","moduleExe":"safcp","parameters":{"xpos":0,"ypos":0,"row":1,"dwo":""},"commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}}],
                    "storageID":"{{{context.StorageId}}}"}
                    """;

                root = await PostAsync(context.Empresa, url, json_content);

                context.UniqueId = root["MD"]?[1]?["UniqueID"]?.GetValue<string>();

                if (string.IsNullOrEmpty(context.UniqueId))
                    throw new Exception("Erro ao obter UniqueId 'safcp2w_processos_customizadosdw_sheetclicked'");
               
                
                //safcp2w_processos_customizadosdw_sheetclicked -2
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_processos_customizados/safcp2w_processos_customizadosdw_sheetclicked";

                json_content = $$$"""
                    {"vm":"{{{context.NewViews}}}","menuPath":"Processos Customizados > Execução dos Processos Customizados","moduleExe":"safcp",
                    "parameters":{"xpos":0,"ypos":0,"row":1,"dwo":"compute_1#{{{context.UniqueId}}}"},"commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}}],
                    "storageID":"{{{context.StorageId}}}"}
                    """;

                await PostAsyncNoResponse(context.Empresa, url, json_content);

                //w_processos_customizadoscb_executarclicked
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_processos_customizados/safcp2w_processos_customizadoscb_executarclicked";

                json_content = $$$"""
                    {"vm":"{{{context.NewViews}}}","menuPath":"Processos Customizados > Execução dos Processos Customizados","moduleExe":"safcp","commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},{"command":"UPDATE_DM_ROW_AND_COL",
                    "data":{"dataManagerId":"{{{context.UniqueId}}}","currentRow":1,"currentControlName":"compute_1","displayedRowCount":10,"currentPage":1}}],
                    "storageID":"{{{context.StorageId}}}"}
                    """;

                root = await PostAsync(context.Empresa, url, json_content);

                context.NewViews2 = root["VD"]?["NewViews"]?[0]?.GetValue<string>();
                context.DataManagerId = root["VD"]?["Commands"]?[0]?["parameters"]?["dataManagerId"]?.GetValue<string>();
                string controlId = root["VD"]?["Commands"]?[2]?["parameters"]?["controlId"]?.GetValue<string>();

                context.ControlNumber = root["VD"]?["Commands"]?[2]?["parameters"]?["controlId"]?
                        .GetValue<string>()
                        .Split('#')[1];

                string uniqueId2 = root["MD"]?[2]?["UniqueID"]?.GetValue<string>();
                context.Id = uniqueId2?.Split('#').LastOrDefault();

                /*context.ProcId_t = root["MD"]?
                            .AsArray()
                            .FirstOrDefault(x => x?["UniqueID"]?
                                .GetValue<string>()?
                                .StartsWith("proc_id_t#") == true)?["UniqueID"]?
                            .GetValue<string>()?
                            .Split('#')
                            .LastOrDefault();
                */
                context.d_lib_proc_processos = root["MD"]?[35]?[0]?.GetValue<string>();

                context.d_lib_proc_lista_arquivos = root["MD"]?[56]?[0]?.GetValue<string>();

                context.IdBotaoListarProcessos = root["MD"]?.AsArray()
                    .OfType<JsonObject>()
                    .Select(o => o["UniqueID"]?.GetValue<string>())
                    .FirstOrDefault(id => id?.StartsWith("pb_listar#", StringComparison.Ordinal) == true);
                /*
                context.ProcessosId = root["MD"]?
                        .AsArray()
                        .FirstOrDefault(x => x?["UniqueID"]?
                            .GetValue<string>()?
                            .StartsWith("t_1#") == true)?["UniqueID"]?
                        .GetValue<string>()?
                        .Split('#')
                        .LastOrDefault();
                */
                context.UniqueIdListaArquivos = root["MD"][185][0].GetValue<string>();

                //context.d_lib_proc_lista_arquivos_header_taxbr = root["MD"]?[169]?[0]?.GetValue<string>();

                //context.AbaProcessosId = context.d_lib_proc_processos;

                //preciso o uniqueid do objeto com nome d_lib_proc_lista_arquivos_header_taxbr, mas às vezes tem duas e a primeira pode ser a errada, então tem que fazer essa maracutaia
                JsonObject obj = root["MD"]!.AsArray()
                .OfType<JsonObject>()
                .FirstOrDefault(o =>
                    o["name"]?.ToString() == "genericas/safobfw/d_lib_proc_lista_arquivos_header_taxbr/d_lib_proc_lista_arquivos_header_taxbr" &&
                    o["column"] is JsonArray cols &&
                    cols.OfType<JsonObject>().Any(c => c["name"]?.ToString() == "todos"));

                context.d_lib_proc_lista_arquivos_header_taxbr = obj?["UniqueID"]?.GetValue<string>();


                if (string.IsNullOrEmpty(context.NewViews2))
                    throw new Exception("Erro ao obter NewViews2 'w_processos_customizadoscb_executarclicked'");
 
                context.TelaAtual = TelaTax.ProcessosCustomizados;
                context.AbaProcessosAtual = AbaProcessosCustomizados.Parametros;
               
                return;

            }
            catch (Exception ex)
            {
                throw;
            }
            
        }

        private static async Task PrepararAbaProcessosCustomizados(TaxContext context, AbaProcessosCustomizados aba)
        {
            if (string.IsNullOrEmpty(context.StorageId) || context.Modulo != "PROCESSOS CUSTOMIZADOS")
                throw new InvalidOperationException("O módulo de processos customizados não está preparado.");

            bool reutilizarTela = context.TelaAtual == TelaTax.ProcessosCustomizados
                && !string.IsNullOrEmpty(context.NewViews2)
                && !string.IsNullOrEmpty(context.DataManagerId)
                && !string.IsNullOrEmpty(context.ControlNumber)
                && !string.IsNullOrEmpty(context.Id)
                && !string.IsNullOrEmpty(context.d_lib_proc_processos)
                && !string.IsNullOrEmpty(context.d_lib_proc_lista_arquivos)
                && !string.IsNullOrEmpty(context.IdBotaoListarProcessos)
                && context.AbaProcessosAtual.HasValue
                && (context.AbaProcessosAtual != AbaProcessosCustomizados.Processos || !string.IsNullOrEmpty(context.IdGridProcessos));

            if (!reutilizarTela)
                await AbrirTelaProcessosCustomizados(context);

            if (context.AbaProcessosAtual == aba)
                return;

            int abaAnterior = (int)context.AbaProcessosAtual!.Value;
            int novaAba = (int)aba;
            context.AbaProcessosAtual = null;

            string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworkselectionchanged";
            string json_content = $$$"""
                {"vm":"{{{context.NewViews2}}}","menuPath":"Processos Customizados > Execução dos Processos Customizados","moduleExe":"safcp","parameters":{"oldindex":{{{abaAnterior}}},"newindex":{{{novaAba}}}},
                "dirty":{"tab_framework#{{{context.NewViews2}}}":{"selectedTabIndex":{{{novaAba}}}}},
                "commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},{"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lib_proc_processos}}}","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}},
                {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lib_proc_lista_arquivos}}}","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}}],
                "storageID":"{{{context.StorageId}}}"}
                """;

            JsonNode root = await PostAsync(context.Empresa, url, json_content);
            if (aba == AbaProcessosCustomizados.Processos)
            {
                string? id = root["MD"]?.AsArray()
                    .FirstOrDefault(x => x?["UniqueID"]?.GetValue<string>()?.StartsWith("pb_abrir#") == true)?
                    ["UniqueID"]?.GetValue<string>()?.Split('#').LastOrDefault();

                id ??= context.IdGridProcessos;
                if (string.IsNullOrEmpty(id))
                    throw new InvalidOperationException("A resposta ao abrir a aba de processos não contém o ID do grid.");

                context.IdGridProcessos = id;
            }

            context.AbaProcessosAtual = aba;
        }

        private static async Task AtualizarListaProcessos(TaxContext context)
        {
            if (string.IsNullOrEmpty(context.IdBotaoListarProcessos))
                throw new InvalidOperationException("Não foi possível obter o identificador do botão de listar processos.");

            string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworktabpage_processosdw_processos_headerbuttonclicked";
            string json_content = $$$"""
                {"vm":"{{{context.NewViews2}}}","menuPath":"Processos Customizados > Execução dos Processos Customizados","moduleExe":"safcp",
                "parameters":{"row":1,"dwo":"{{{context.IdBotaoListarProcessos}}}"},
                "commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},
                {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lib_proc_processos}}}","currentRow":1,"currentControlName":"","displayedRowCount":10,"currentPage":1}},
                {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lib_proc_lista_arquivos}}}","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}}],
                "storageID":"{{{context.StorageId}}}"}
                """;

            JsonNode root = await PostAsync(context.Empresa, url, json_content);
            bool gridAtualizado = root["MD"] is JsonArray metadata
                && metadata.OfType<JsonObject>().Any(o =>
                    o["UniqueID"]?.GetValue<string>() == context.IdGridProcessos
                    && o["dirty"]?.GetValue<bool>() == true);

            if (!gridAtualizado)
                throw new InvalidOperationException("A resposta do Tax One não confirmou a atualização do grid de processos.");
        }

        public static async Task<TaxApiResponse> ProgramarRelatorio(TaxContext context, ParametrosProcessosCustomizados parametros, IProgress<Progresso>? progresso = null)
        {
            string modulo = "PROCESSOS CUSTOMIZADOS";

            try
            {
                if (string.IsNullOrEmpty(Config.Cookie))
                    throw new ArgumentException("Cookie não encontrado!");

                progresso?.Report(new Progresso($"Programando relatório para {context.Empresa}", 1));

                if (string.IsNullOrEmpty(context.StorageId) || context.Modulo != modulo)
                {
                    await ObterStorageId(context);
                    if (string.IsNullOrEmpty(context.StorageId)) return new TaxApiResponse(false, "Falha ao obter StorageId", context.Empresa);

                    progresso?.Report(new Progresso($"Programando relatório para {context.Empresa}", 15));
               
                    await SelecionaEmpresaEModulo(context, modulo);
                    if (string.IsNullOrEmpty(context.StorageId)) return new TaxApiResponse(false, "Falha ao selecionar empresa e módulo", context.Empresa);
                }


                progresso?.Report(new Progresso($"Programando relatório para {context.Empresa}", 30));

                await PrepararAbaProcessosCustomizados(context, AbaProcessosCustomizados.Parametros);


                progresso?.Report(new Progresso($"Programando relatório para {context.Empresa}", 45));

                //ConfigurarParâmetros
                //Atualiza também os valores "N" para limpar seleções de uma programação anterior.
                var ordensAtualizadas = new List<int> { 3, 4, 5, 6, 7, 9, 12, 13, 14, 16, 17, 19 };

                progresso?.Report(new Progresso($"Programando relatório para {context.Empresa}", 65));

                await ParametrosRelatorio(context, ordensAtualizadas, parametros);

                progresso?.Report(new Progresso($"Programando relatório para {context.Empresa}", 80));

                //Executar
                //safobfww_lib_proctab_frameworktabpage_parametrosdw_parametros_headerbuttonclicked
                string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworktabpage_parametrosdw_parametros_headerbuttonclicked";

                string json_content = $$$"""
                    {"vm":"{{{context.NewViews2}}}","menuPath":"Processos Customizados > Execução dos Processos Customizados","moduleExe":"safcp",
                    "parameters":{"row":1,"dwo":"pb_executar#{{{context.Id}}}"},
                    "commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},{"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"5e","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}},{"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"61","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}}],
                    "storageID":"{{{context.StorageId}}}"}
                    """;

                progresso?.Report(new Progresso($"Programando relatório para {context.Empresa}", 95));

                var root = await PostAsync(context.Empresa, url, json_content);
                string? retorno = root["VD"]?["Commands"]?[0]?["parameters"]?["text"]?.GetValue<string>();

                if(string.IsNullOrEmpty(retorno))
                    return new TaxApiResponse(false, "Falha ao programar job", context.Empresa);

                return new TaxApiResponse(true, retorno, context.Empresa);
            }
            catch (Exception ex)
            {
                context.TelaAtual = null;
                context.AbaProcessosAtual = null;
                progresso?.Report(new Progresso($"Falha {context.Empresa}", 100));
                return new TaxApiResponse(false, $"Falha ao executar HTTP POST: {ex.Message}", context.Empresa);

            }
            finally
            {
                progresso?.Report(new Progresso($"Finalizado {context.Empresa}", 100));
            }
        }

        public static async Task<TaxApiResponse> ObterRelatorio(TaxContext context,  IProgress<Progresso>? progresso = null)
        {
            string modulo = "PROCESSOS CUSTOMIZADOS";
            progresso?.Report(new Progresso($"0%", 0));
            string url, json_content;
            JsonNode? root;               

            try
            {
                if (string.IsNullOrEmpty(Config.Cookie))
                    throw new ArgumentException("Cookie não encontrado!");

                if (string.IsNullOrEmpty(context.StorageId) || context.Modulo != modulo)
                {
                    await ObterStorageId(context);
                    if (string.IsNullOrEmpty(context.StorageId)) return new TaxApiResponse(false, "Falha ao obter StorageId", context.Empresa);

                    progresso?.Report(new Progresso($"15%", 15));

                    await SelecionaEmpresaEModulo(context, modulo);
                    if (string.IsNullOrEmpty(context.StorageId)) return new TaxApiResponse(false, "Falha ao selecionar empresa e módulo", context.Empresa);
                }

                progresso?.Report(new Progresso($"50%", 50));

                await PrepararAbaProcessosCustomizados(context, AbaProcessosCustomizados.Processos);

                progresso?.Report(new Progresso($"65%", 65));

                await AtualizarListaProcessos(context);

                progresso?.Report(new Progresso($"80%", 80));

                //obter relatorios
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/getDataBundlePage?count=5&dataManagerId={context.IdGridProcessos}&start=1";

                json_content = $$$"""
                    {"storageID":"{{{context.StorageId}}}"}
                    """;

                root = await PostAsync(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"100%", 100));

                List<ProcessoRelatorio> processos = new();

                JsonArray registros = root[3]!.AsArray();

                foreach (JsonNode? node in registros)
                {
                    JsonArray item = node!.AsArray();

                    processos.Add(new ProcessoRelatorio
                    {
                        NumProcesso = item[3]!.GetValue<int>(),
                        InicioProcessamento = item[4]!.GetValue<string>(),
                        FimProcessamento = item[5]!.GetValue<string>(),
                        Usuario = item[8]!.GetValue<string>(),
                        Status = item[9]!.GetValue<string>().ToUpper(),
                        Detalhes = item[10]?.GetValue<string>(),
                    });
                }

                var retorno = new TaxApiResponse(true, "Sucesso", context.Empresa);
                retorno.ProcessosRelatorio = processos;

                return retorno;
            }
            catch (Exception ex)
            {
                context.TelaAtual = null;
                context.AbaProcessosAtual = null;
                progresso?.Report(new Progresso($"100%", 100));
                return new TaxApiResponse(false, $"Falha ao executar HTTP POST: {ex.Message}", context.Empresa);
            }
        }

        public static async Task<TaxApiResponse> VerificaUltimoRelatorioConcluido(TaxContext context)
        {

            string url, json_content;
            string modulo = "PROCESSOS CUSTOMIZADOS";
            JsonNode? root;

            try
            {
                if (string.IsNullOrEmpty(Config.Cookie))
                    throw new ArgumentException("Cookie não encontrado!");

                if (string.IsNullOrEmpty(context.StorageId) || context.Modulo != modulo)
                {
                    await ObterStorageId(context);
                    if (string.IsNullOrEmpty(context.StorageId)) return new TaxApiResponse(false, "Falha ao obter StorageId", context.Empresa);

                    await SelecionaEmpresaEModulo(context, modulo);
                    if (string.IsNullOrEmpty(context.StorageId)) 
                        return new TaxApiResponse(false, "Falha ao selecionar empresa e módulo", context.Empresa);
                }


                await PrepararAbaProcessosCustomizados(context, AbaProcessosCustomizados.Processos);

                await AtualizarListaProcessos(context);

                //obter relatorios
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/getDataBundlePage?count=1&dataManagerId={context.IdGridProcessos}&start=1";

                json_content = $$$"""
                    {"storageID":"{{{context.StorageId}}}"}
                    """;

                root = await PostAsync(context.Empresa, url, json_content);

                JsonArray registros = root[3]!.AsArray();

                if (registros[0]![9]!.GetValue<string>().Equals("ENCERRADO", StringComparison.OrdinalIgnoreCase))
                {
                    var retorno = new TaxApiResponse(true, $"Sucesso", context.Empresa) { Completed = true };

                    retorno.ProcessosRelatorio = new();

                    retorno.ProcessosRelatorio.Add(new ProcessoRelatorio
                    {
                        NumProcesso = registros[0]![3]!.GetValue<int>(),
                        InicioProcessamento = registros[0]![4]!.GetValue<string>(),
                        FimProcessamento = registros[0]![5]!.GetValue<string>(),
                        Usuario = registros[0]![8]!.GetValue<string>(),
                        Status = registros[0]![9]!.GetValue<string>().ToUpper(),
                        Detalhes = registros[0]![10]?.GetValue<string>(),
                    });

                    return retorno;
                }
                else
                    return new TaxApiResponse(true, $"Sucesso", context.Empresa) { Completed = false};

            }
            catch (Exception ex)
            {
                context.TelaAtual = null;
                context.AbaProcessosAtual = null;
                return new TaxApiResponse(false, $"Falha ao executar HTTP POST: {ex.Message}", context.Empresa);
            }
        }

        public static async Task<bool> BaixarRelatorio(TaxContext context, int row, int procId, string path = null)
        {
            
            if (string.IsNullOrEmpty(Config.Cookie))
                throw new ArgumentException("Cookie não encontrado!");

            await PrepararAbaProcessosCustomizados(context, AbaProcessosCustomizados.Processos);

            //safobfww_lib_proctab_frameworktabpage_processosdw_processosbuttonclicked
            string url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworktabpage_processosdw_processosbuttonclicked";

            string json_content = $$$"""
            {"vm":"{{{context.NewViews2}}}","menuPath":"Processos Customizados > Execução dos Processos Customizados","moduleExe":"safcp",
            "parameters":{"row":{{{row}}},"dwo":"pb_abrir#{{{context.d_lib_proc_processos}}}"},"commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},
            {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lib_proc_processos}}}","currentRow":1,"currentControlName":"pb_abrir","displayedRowCount":10,"currentPage":1}},
            {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lib_proc_lista_arquivos}}}","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}}],
            "storageID":"{{{context.StorageId}}}"}
            """;
                

            context.AbaProcessosAtual = null;
            var root = await PostAsync(context.Empresa, url, json_content);
            context.AbaProcessosAtual = AbaProcessosCustomizados.Processos;

            var md = root["MD"]!.AsArray();


            if (string.IsNullOrEmpty(path))
            {
                using FolderBrowserDialog dialog = new FolderBrowserDialog();

                dialog.Description = "Selecione a pasta para salvar os PDFs";

                if (dialog.ShowDialog() != DialogResult.OK)
                    return false;

                path = dialog.SelectedPath;
            }


            var downloads = new List<Task>();

            string? idBuraco = LocalizarDataManagerId(md, "Buraco Nota");

            if (idBuraco is not null)
            {
                string urlBuraco = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/printDataManager?dataManagerId={idBuraco}&storageID={context.StorageId}";
                string arquivoBuraco = Path.Combine(path, $"BURACO_{context.Empresa}.pdf");
                downloads.Add(BaixarArquivoAsync(context.Empresa, urlBuraco, arquivoBuraco));

            }

            string? idItens = LocalizarDataManagerId(md, "Itens por Estabelecimento");

            if (idItens is not null)
            {
                string urlItens = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/printDataManager?dataManagerId={idItens}&storageID={context.StorageId}";
                string arquivoItens = Path.Combine(path, $"ITENS_{context.Empresa}.pdf");
                downloads.Add(BaixarArquivoAsync(context.Empresa, urlItens, arquivoItens));
            }

            string? idNotas = LocalizarDataManagerId(md, "Notas Estabelecimento");

            if (idNotas is not null)
            {
                string urlNotas = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/printDataManager?dataManagerId={idNotas}&storageID={context.StorageId}";
                string arquivoNotas = Path.Combine(path, $"NOTAS_{context.Empresa}.pdf");
                downloads.Add(BaixarArquivoAsync(context.Empresa, urlNotas, arquivoNotas));
            }

            string? idCanceladas = LocalizarDataManagerId(md, "Notas Canceladas");

            if (idCanceladas is not null)
            {
                string urlCanceladas = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/printDataManager?dataManagerId={idCanceladas}&storageID={context.StorageId}";
                string arquivoCanceladas = Path.Combine(path, $"CANC_{context.Empresa}.pdf");
                downloads.Add(BaixarArquivoAsync(context.Empresa, urlCanceladas, arquivoCanceladas));
            }

            string? idIcms = LocalizarDataManagerId(md, "Mont. ICMS Res. Estab.");

            if (idIcms is not null)
            {
                string urlCanceladas = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/printDataManager?dataManagerId={idIcms}&storageID={context.StorageId}";
                string arquivoCanceladas = Path.Combine(path, $"ICMS_{context.Empresa}.pdf");
                downloads.Add(BaixarArquivoAsync(context.Empresa, urlCanceladas, arquivoCanceladas));
            }

              
            await Task.WhenAll(downloads);

            //Se o procid for informado, baixa os arquivos zip da área de transferencia do tax
            if(procId > 0)
            {

                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/getDataBundlePage?count=10&dataManagerId={context.d_lib_proc_lista_arquivos}&start=1";

                json_content = $$$"""
                        {
                        "storageID": "{{{context.StorageId}}}"
                    }
                    """;

                root = await PostAsync(context.Empresa, url, json_content);
                int total_itens = root[0]?[0]?.GetValue<int>() ?? 0;

                if (total_itens == 0) return true;

                bool jaExisteAreaTransferencia = await BaixarAreaTransferenciaPorProcId(context, procId, path);

                if (jaExisteAreaTransferencia) return true;

                //trocar para aba ARQUIVOS
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworkselectionchanged";

                    
                json_content = $$$"""
                { "vm": "{{{context.NewViews2}}}",
                    "menuPath": "Processos Customizados > Execução dos Processos Customizados","moduleExe": "safcp",
                    "parameters": {"oldindex": 2,"newindex": 4},"dirty": {"tab_framework#{{{context.NewViews2}}}": {"selectedTabIndex": 4}},"commands": [{"command": "UPDATE_CURRENT_KEY","data": {"key": "none"} },
                    {"command": "UPDATE_DM_ROW_AND_COL","data": {"dataManagerId": "{{{context.d_lib_proc_processos}}}","currentRow": 1,"currentControlName": "pb_abrir","displayedRowCount": 10,"currentPage": 1}},
                    {"command": "UPDATE_DM_ROW_AND_COL","data": {"dataManagerId": "{{{context.d_lib_proc_lista_arquivos}}}","currentRow": 1,"currentControlName": "","displayedRowCount": 10,"currentPage": 1}}],
                    "storageID": "{{{context.StorageId}}}"}
                """;

                context.AbaProcessosAtual = null;
                await PostAsyncNoResponse(context.Empresa, url, json_content);
                context.AbaProcessosAtual = AbaProcessosCustomizados.Arquivos;
                                
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/ResumeOperation/PerformMultiOperation";

                json_content = $$$"""
                {
                    "menuPath": "Processos Customizados > Execução dos Processos Customizados",
                    "moduleExe": "safcp",
                    "parameters": {
                    "targetName": "safcp",
                    "args": [
                        [
                        "safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworktabpage_arqdw_arquivos_headerclicked",
                        "{\"vm\":\"{{{context.NewViews2}}}\",\"menuPath\":\"Processos Customizados > Execução dos Processos Customizados\",\"moduleExe\":\"safcp\",\"parameters\":{\"ypos\":0,\"row\":1,\"dwo\":\"todos#{{{context.d_lib_proc_lista_arquivos_header_taxbr}}}\"},\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lib_proc_processos}}}\",\"currentRow\":1,\"currentControlName\":\"pb_abrir\",\"displayedRowCount\":10,\"currentPage\":1}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lib_proc_lista_arquivos}}}\",\"currentRow\":1,\"currentControlName\":\"c_selecionar\",\"displayedRowCount\":10,\"currentPage\":1}}]}",
                        "{{{context.NewViews2}}}",
                        "safcp"
                        ],
                        [
                        "safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworktabpage_arqdw_arquivos_headeritemchanged",
                        "{\"vm\":\"{{{context.NewViews2}}}\",\"menuPath\":\"Processos Customizados > Execução dos Processos Customizados\",\"moduleExe\":\"safcp\",\"parameters\":{\"row\":1,\"dwo\":\"todos#{{{context.d_lib_proc_lista_arquivos_header_taxbr}}}\",\"data\":\"1\"},\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_BUNDLE_CURRENT_ROW_DELAYED\",\"data\":{\"dataManagerId\":\"4e\",\"bundle\":[{\"0\":\"char(500)\",\"1\":\"char(1)\",\"2\":\"number\",\"3\":\"char(1)\",\"4\":\"char(1)\"},{},[[{\"WM$%S\":3,\"WM$%CS\":\"11011\",\"computed\":{}},\"TAXONEDIR_ENERGISA\",\"S\",0,\"N\",\"1\"]],[\"diretorio\",\"localizacao\",\"max_size\",\"gera_sem_num_processo\",\"todos\"]],\"updatedColumns\":[5]}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lib_proc_processos}}}\",\"currentRow\":1,\"currentControlName\":\"pb_abrir\",\"displayedRowCount\":10,\"currentPage\":1}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lib_proc_lista_arquivos}}}\",\"currentRow\":1,\"currentControlName\":\"c_selecionar\",\"displayedRowCount\":10,\"currentPage\":1}}]}",
                        "{{{context.NewViews2}}}",
                        "safcp"
                        ]
                    ]
                    },
                    "commands": [
                    {
                        "command": "UPDATE_CURRENT_KEY",
                        "data": {
                        "key": "none"
                        }
                    },
                    {
                        "command": "UPDATE_DM_ROW_AND_COL",
                        "data": {
                        "dataManagerId": "{{{context.d_lib_proc_processos}}}",
                        "currentRow": 1,
                        "currentControlName": "pb_abrir",
                        "displayedRowCount": 10,
                        "currentPage": 1
                        }
                    },
                    {
                        "command": "UPDATE_DM_ROW_AND_COL",
                        "data": {
                        "dataManagerId": "{{{context.d_lib_proc_lista_arquivos}}}",
                        "currentRow": 1,
                        "currentControlName": "c_selecionar",
                        "displayedRowCount": 10,
                        "currentPage": 1
                        }
                    }
                    ],
                    "storageID": "{{{context.StorageId}}}"
                }
                """;

                await PostAsyncNoResponse(context.Empresa, url, json_content);

                //SALVAR ARQUIVOS SELECIONADOS
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safcp2/w_lib_proc_customizado_taxbr/safobfww_lib_proctab_frameworktabpage_arqdw_arquivos_headerbuttonclicked";

                json_content = $$$"""
                {
                    "vm": "{{{context.NewViews2}}}",
                    "menuPath": "Processos Customizados > Execução dos Processos Customizados",
                    "moduleExe": "safcp",
                    "parameters": {
                    "row": 1,
                    "dwo": "pb_salvar#{{{context.d_lib_proc_lista_arquivos_header_taxbr}}}"
                    },
                    "commands": [
                    {
                        "command": "UPDATE_CURRENT_KEY",
                        "data": {
                        "key": "none"
                        }
                    },
                    {
                        "command": "UPDATE_DM_ROW_AND_COL",
                        "data": {
                        "dataManagerId": "{{{context.d_lib_proc_processos}}}",
                        "currentRow": 1,
                        "currentControlName": "pb_abrir",
                        "displayedRowCount": 10,
                        "currentPage": 1
                        }
                    },
                    {
                        "command": "UPDATE_DM_ROW_AND_COL",
                        "data": {
                        "dataManagerId": "{{{context.d_lib_proc_lista_arquivos}}}",
                        "currentRow": 1,
                        "currentControlName": "c_selecionar",
                        "displayedRowCount": 10,
                        "currentPage": 1
                        }
                    }
                    ],
                    "storageID": "{{{context.StorageId}}}"
                }
                """;

                root = await PostAsync(context.Empresa, url, json_content);

                if (root[2]?[0]?[0]?[0]?["text"].GetValue<string>() != "Operação realizada com sucesso.")
                    return false;

                Thread.Sleep(3000);

                await BaixarAreaTransferenciaPorProcId(context, procId, path);
            }

            return true;
            

        }

        public static async Task<bool> BaixarAreaTransferenciaPorProcId(TaxContext context, int procId, string path)
        {
            //ACESSAR ÁREA DE TRANSFERENCIA DE ARQUIVOS
            string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/NAS/fileTransfer/files?isZipFileOnly=true";

            var request = new HttpRequestMessage(HttpMethod.Get, url);
            AddHeaders(request, context.Empresa);
            using HttpResponseMessage response = await _client.SendAsync(request);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync();

            var jsonArray = JsonNode.Parse(content)?.AsArray();

            var resultado = jsonArray?
                .Where(node => node["name"]?.ToString().Contains(procId.ToString()) == true)
                .GroupBy(node =>
                {
                    var nome = node["name"]?.ToString() ?? "";

                    // Remove a extensão
                    nome = Path.GetFileNameWithoutExtension(nome);

                    // Remove tudo após o último "_"
                    int ultimoUnderscore = nome.LastIndexOf('_');
                    return ultimoUnderscore > 0
                        ? nome.Substring(0, ultimoUnderscore)
                        : nome;
                })
                .Select(group => group
                    .OrderByDescending(n => n["fileDate"]?.GetValue<long>() ?? 0)
                    .First())
                .Select(node => new
                {
                    Name = node["name"]?.ToString(),
                    HashPath = node["hashPath"]?.GetValue<long>()
                })
                .ToList();

            var downloads = new List<Task>();

            if (resultado.Count == 0) return false;

            foreach (var item in resultado)
            {
                string path_ = Path.Combine(path, item.Name);
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/NAS/fileTransfer/files/download?hash={item.HashPath}&path=Download%5C{item.Name}";
                downloads.Add(BaixarArquivoAsync(context.Empresa, url, path_));
                //Console.WriteLine($"Nome: {item.Name} | HashPath: {item.HashPath}");
            }
            await Task.WhenAll(downloads);

            return true;
        }

        //Atualiza os parâmetros do relatório em um único bundle
        public static async Task ParametrosRelatorio(TaxContext context, IReadOnlyCollection<int> ordensAtualizadas, ParametrosProcessosCustomizados parametros)
        {
            //safobfwuo_lib_proc_parametrosdw_parametrositemchanged
            var url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safobfw/uo_lib_proc_parametros/safobfwuo_lib_proc_parametrosdw_parametrosclicked";
            string ordensJson = JsonSerializer.Serialize(ordensAtualizadas);

            var json_content = $$$"""
                                {
                  "vm": "{{{context.ControlNumber}}}",
                  "menuPath": "Processos Customizados > Execução dos Processos Customizados",
                  "moduleExe": "safcp",
                  "parameters": {
                    "xpos": 0,
                    "ypos": 0,
                    "row": 0
                  },
                  "commands": [
                    {
                      "command": "UPDATE_CURRENT_KEY",
                      "data": {
                        "key": "none"
                      }
                    },
                    {
                      "command": "UPDATE_DM_ROW_AND_COL",
                      "data": {
                        "dataManagerId": "{{{context.d_lib_proc_lista_arquivos}}}",
                        "currentRow": 0,
                        "currentControlName": "",
                        "displayedRowCount": 10,
                        "currentPage": 1
                      }
                    },
                    {
                      "command": "UPDATE_DM_ROW_AND_COL",
                      "data": {
                        "dataManagerId": "{{{context.d_lib_proc_processos}}}",
                        "currentRow": 0,
                        "currentControlName": "",
                        "displayedRowCount": 10,
                        "currentPage": 1
                      }
                    },
                    {
                      "command": "UPDATE_BUNDLE_CURRENT_ROW_DELAYED",
                      "data": {
                        "dataManagerId": "{{{context.DataManagerId}}}",
                        "bundle": [
                          {
                            "0": "char(120)",
                            "1": "char(120)",
                            "2": "char(120)",
                            "3": "char(120)",
                            "4": "date",
                            "5": "date",
                            "6": "char(120)",
                            "7": "char(120)",
                            "8": "char(120)",
                            "9": "char(120)",
                            "10": "char(120)",
                            "11": "char(120)",
                            "12": "char(120)",
                            "13": "char(120)",
                            "14": "char(120)",
                            "15": "char(120)",
                            "16": "char(120)",
                            "17": "char(120)",
                            "18": "char(120)"
                          },
                          {},
                          [
                            [
                              {
                                "WM$%S": 3,
                                "WM$%CS": "1111111111111111111",
                                "computed": {}
                              },
                              "S",
                              "S",
                                "{{{parametros.Empresa}}}",
                                "{{{parametros.Estabelecimento}}}",
                                "{{{parametros.DataInicio}}}",
                                "{{{parametros.DataFim}}}",
                                "{{{parametros.BuracoNota}}}",
                                "N",
                                "{{{parametros.DiferencaCapaItem}}}",
                                "N",
                                "N",
                                "{{{parametros.IcmsResumido}}}",
                                "{{{parametros.NotasSemItem}}}",
                                "{{{parametros.QuantidadeItens}}}",
                                "N",
                                "{{{parametros.QuantidadeNotas}}}",
                                "{{{parametros.QuantidadeCanceladas}}}",
                                "N",
                                "{{{parametros.ExtracaoCanceladas}}}"
                            ]
                          ],
                          [
                            "col1",
                            "col2",
                            "col3",
                            "col4",
                            "col5",
                            "col6",
                            "col9",
                            "col10",
                            "col11",
                            "col12",
                            "col13",
                            "col14",
                            "col15",
                            "col16",
                            "col17",
                            "col18",
                            "col19",
                            "col20",
                            "col21"
                          ]
                        ],
                        "updatedColumns": {{{ordensJson}}}
                      }
                    }
                  ],
                  "storageID": "{{{context.StorageId}}}"
                }
                """;

             await PostAsync(context.Empresa, url, json_content);

        }

        #endregion


        public static async Task PrepararAmbienteJobImportacao(TaxContext context)
        {
            context.TelaAtual = null;

            string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/ResumeOperation/prepareStartupApp";

            string json_content = $$$"""
                    {"storageID": "{{{context.StorageId}}}"}
                """;
            //Não tem retorno
            await PostAsyncNoResponse(context.Empresa, url, json_content);

            url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm1/safil/safilcm1safilopen";

            //Reaproveita o json anterior
            await PostAsyncNoResponse(context.Empresa, url, json_content);
        }

        #region LOGS PROCESSOS IMPORTACAO
        public static async Task<TaxApiResponse> ObterLogsProcessosImportacao(string empresa, ParametrosRelatorioImportacao parametros, IProgress<Progresso>? progresso = null)
        {
            TaxContext context = GetContext(empresa);
           
            try
            {
                string modulo = "JOB SERVIDOR";

                if (string.IsNullOrEmpty(Config.Cookie))
                    throw new ArgumentException("Cookie não encontrado!");

                if (string.IsNullOrEmpty(context.StorageId) || context.Modulo != modulo)
                {
                    await ObterStorageId(context);
                    if (string.IsNullOrEmpty(context.StorageId)) return new TaxApiResponse(false, "Falha ao obter StorageId", context.Empresa);
                    
                    progresso?.Report(new Progresso($"15%", 15));

                    await SelecionaEmpresaEModulo(context, modulo);

                    if (string.IsNullOrEmpty(context.StorageId))
                        throw new Exception("Falha ao selecionar empresa e módulo");

                    progresso?.Report(new Progresso($"30%", 30));

                    await PrepararAmbienteJobImportacao(context);
                }

                progresso?.Report(new Progresso($"50%", 50));

                bool reutilizarTela = context.TelaAtual == TelaTax.RelatorioImportacao
                    && context.Modulo == modulo
                    && !string.IsNullOrEmpty(context.StorageId)
                    && !string.IsNullOrEmpty(context.NewViews)
                    && !string.IsNullOrEmpty(context.DataManagerId)
                    && !string.IsNullOrEmpty(context.d_consulta_rel_proc_imp_grid);

                JsonNode root;
                string url;
                string json_content;

                if (!reutilizarTela)
                {
                    //Abrir tela Controles>Relatórios>Importação
                    url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm2/m_mdi_safil/m_importacaonovaclicked";

                    json_content = $$$"""
                            {"vm": "a","menuPath": "Controles > Relatórios > Relatório por Processo > Importação","moduleExe": "safil","commands": [{"command": "UPDATE_CURRENT_KEY","data": {"key": "none"}}],
                            "storageID": "{{{context.StorageId}}}"}
                        """;

                    root = await PostAsync(context.Empresa, url, json_content);

                    context.NewViews = root["VD"]?["NewViews"]?[0]?.GetValue<string>();
                    context.DataManagerId = root["VD"]?["Commands"]?[0]?["parameters"]?["dataManagerId"]?.GetValue<string>();

                    JsonObject? obj = root["MD"]?.AsArray()
                        .OfType<JsonObject>()
                        .FirstOrDefault(o =>
                            o["name"]?.ToString() == "safil/safilcm3/d_consulta_rel_proc_imp_grid/d_consulta_rel_proc_imp_grid");

                    context.d_consulta_rel_proc_imp_grid = obj?["UniqueID"]?.GetValue<string>();

                    if (string.IsNullOrEmpty(context.NewViews))
                        throw new InvalidOperationException("A resposta ao abrir a tela não contém NewViews.");

                    if (string.IsNullOrEmpty(context.DataManagerId))
                        throw new InvalidOperationException("A resposta ao abrir a tela não contém o dataManagerId dos filtros.");

                    if (string.IsNullOrEmpty(context.d_consulta_rel_proc_imp_grid))
                        throw new InvalidOperationException("A resposta ao abrir a tela não contém o ID do grid de processos.");
                }

                progresso?.Report(new Progresso($"60%", 60));

                var colunasAtualizadas = new List<int> { 2, 3 };

                if (!string.IsNullOrEmpty(parametros.Usuario))
                    colunasAtualizadas.Add(6);

                if (!string.IsNullOrEmpty(parametros.Estabelecimento))
                    colunasAtualizadas.Add(8);

                if (!string.IsNullOrEmpty(parametros.Descricao))
                    colunasAtualizadas.Add(9);

                await ParametroLogProcessoImportacao(context, "dat_inicio", colunasAtualizadas, parametros);

                progresso?.Report(new Progresso($"70%", 70));
                
                      //Botão pesquisar
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_consulta_rel_proc_imp/safilcm3w_consulta_rel_proc_impcb_pesquisarclicked";

                json_content = $$$"""
                      {"vm": "{{{context.NewViews}}}",
                      "menuPath": "Controles > Relatórios > Relatório por Processo > Importação",
                      "moduleExe": "safil",
                      "commands": [
                        {
                          "command": "UPDATE_CURRENT_KEY",
                          "data": {
                            "key": "none"
                          }
                        },
                        {
                          "command": "UPDATE_DM_ROW_AND_COL",
                          "data": {
                            "dataManagerId": "{{{context.DataManagerId}}}",
                            "currentRow": 0,
                            "currentControlName": "",
                            "displayedRowCount": 0,
                            "currentPage": 1
                          }
                        }
                      ],
                      "storageID": "{{{context.StorageId}}}"
                    }
                    """;

                await PostAsyncNoResponse(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"80%", 80));

                //Recuperar dados
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/getDataBundlePage?count=100&dataManagerId={context.d_consulta_rel_proc_imp_grid}&start=1";

                json_content = $$$"""
                    {
                      "storageID": "{{{context.StorageId}}}"
                    }
                    """;

                root = await PostAsync(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"90%", 90));

                List<ProcessoImportacao> processos = new();

                foreach (JsonArray linha in root[3]!.AsArray())
                {

                    processos.Add(new ProcessoImportacao
                    {
                        NumProcesso = linha[2]!.GetValue<int>(),
                        //CodEmpresa = linha[3]?.GetValue<string>(),
                        CodEstab = linha[4]?.GetValue<string>(),
                        //IndProcesso = linha[5]!.GetValue<string>(),
                        Status = linha[6]!.GetValue<string>(),
                        CodUsuario = linha[8]!.GetValue<string>(),
                        Descricao = linha[9]!.GetValue<string>(),
                        QtdLido = linha[13]!.GetValue<int>(),
                        QtdIns = linha[14]!.GetValue<int>(),
                        QtdAlt = linha[15]!.GetValue<int>(),
                        QtdIgn = linha[16]!.GetValue<int>(),
                        QtdErr = linha[17]!.GetValue<int>(),
                        DataIni = DateTime.ParseExact(linha[7]!.GetValue<string>(),"ddMMyyyyHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None),
                        DataFim = DateTime.ParseExact(linha[10]!.GetValue<string>(),"ddMMyyyyHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None),
                        DataIniMovto = linha[11] is null ? DateTime.MinValue : DateTime.ParseExact(linha[11]!.GetValue<string>(),"ddMMyyyyHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None),
                        DataFimMovto = linha[12] is null ? DateTime.MinValue : DateTime.ParseExact(linha[12]!.GetValue<string>(),"ddMMyyyyHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None),

                    });
                }
                var response = new TaxApiResponse(true, $"Sucesso", context.Empresa);

                response.ProcessosImportacao = processos;
                context.TelaAtual = TelaTax.RelatorioImportacao;

                return response;

            }
            catch (Exception ex)
            {
                context.TelaAtual = null;
                return new TaxApiResponse(false, $"Falha ao obter logs dos processos de importação: {ex.Message}", context.Empresa);
            }
            finally { progresso?.Report(new Progresso($"100%", 100)); }
        }

        public static async Task ParametroLogProcessoImportacao(TaxContext context, string dwo, int index, ParametrosRelatorioImportacao parametros)
        {
            await ParametroLogProcessoImportacao(context, dwo, new[] { index }, parametros);
        }

        private static async Task ParametroLogProcessoImportacao(TaxContext context, string dwo, IReadOnlyCollection<int> indices, ParametrosRelatorioImportacao parametros)
        {
            string usuarioJson = JsonSerializer.Serialize(string.IsNullOrEmpty(parametros.Usuario) ? null : parametros.Usuario);
            string estabelecimentoJson = JsonSerializer.Serialize(string.IsNullOrEmpty(parametros.Estabelecimento) ? null : parametros.Estabelecimento);
            string descricaoJson = JsonSerializer.Serialize(string.IsNullOrEmpty(parametros.Descricao) ? null : parametros.Descricao);
            string indicesJson = JsonSerializer.Serialize(indices);

            string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_consulta_rel_proc_imp/safgnfw1w_sheet_dw_simplesdw_sheetclicked";

            string json_content = $$$"""
                {
                "vm": "{{{context.NewViews}}}",
                "menuPath": "Controles > Relatórios > Relatório por Processo > Importação",
                "moduleExe": "safil","parameters": {"xpos": 0,"ypos": 0,"row": 1,"dwo": "{{{dwo}}}#{{{context.DataManagerId}}}"},
                "commands": [{"command": "UPDATE_BUNDLE_CURRENT_ROW_DELAYED","data": {"dataManagerId": "{{{context.DataManagerId}}}","bundle": [{"0": "number","1": "date","2": "date","3": "char(1)","4": "number","5": "char(100)","6": "char(3)","7": "char(6)","8": "char(8)"},{},[[{"WM$%S": 2,"WM$%CS": "000000000","computed": {}},
                        null,
                        "{{{parametros.DataInicio.ToString("ddMMyyyy000000")}}}",
                        "{{{parametros.DataFim.ToString("ddMMyyyy000000")}}}",
                        " ",
                        null,
                        {{{usuarioJson}}},
                        null,
                        {{{estabelecimentoJson}}},
                        {{{descricaoJson}}}]],
                        [
                        "num_proc",
                        "dat_inicio",
                        "dat_fim",
                        "ind_situacao",
                        "num_proc_fim",
                        "usuario",
                        "cod_empresa",
                        "cod_estab",
                        "descricao"
                        ]
                    ],
                    "updatedColumns": {{{indicesJson}}}
                    }
                },
                {"command": "UPDATE_DM_ROW_AND_COL","data": {"dataManagerId": "{{{context.d_consulta_rel_proc_imp_grid}}}","currentRow": 0,"currentControlName": "","displayedRowCount": 0,"currentPage": 1}}],
                "storageID": "{{{context.StorageId}}}"}
            """;
                
            await PostAsyncNoResponse(context.Empresa, url, json_content);
        }

        public static async Task<TaxApiResponse> BaixarRelatorioProcessoImportacao(TaxContext context, int row, string path)
        {
            context.TelaAtual = null;

            if (string.IsNullOrEmpty(Config.Cookie))
                throw new ArgumentException("Cookie não encontrado!");

            //safobfww_lib_proctab_frameworktabpage_processosdw_processosbuttonclicked
            string url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_consulta_rel_proc_imp/safilcm3w_consulta_rel_proc_impdw_importacaoitemchanged";

            string json_content = $$$"""
                {"vm":"{{{context.NewViews}}}","menuPath":"Controles > Relatórios > Relatório por Processo > Importação","moduleExe":"safil",
                "parameters":{"row":{{{row}}},"dwo":"acao#{{{context.d_consulta_rel_proc_imp_grid}}}","data":"1"},
                "commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},{"command":"UPDATE_BUNDLE_DELAYED",
                "data":{"dataManagerId":"{{{context.d_consulta_rel_proc_imp_grid}}}","updatedRows":[1],"bundle":[{"0":"char(1)","1":"decimal(0)","2":"char(3)","3":"char(6)","4":"char(3)","5":"char(22)","6":"datetime","7":"char(100)","8":"char(8)","9":"datetime","10":"datetime","11":"datetime","12":"decimal(0)","13":"decimal(0)","14":"decimal(0)","15":"decimal(0)","16":"decimal(0)"},{},
                [[{"WM$%S":0,"computed":{}},"1",1272607,"191",null,"IMP","Finalizado com sucesso","28072026090654","Energisa.ips10","IMPX431","28072026090726","01011900000000","28072026000000",67149,66171,0,978,0]],["acao","num_processo","cod_empresa","cod_estab","ind_processo","status","data_ini","cod_usuario","descricao","parametros.DataFim","data_ini_movto","parametros.DataFim_movto","qtd_lido","qtd_ins","qtd_alt","qtd_ign","qtd_err"]],"dirtyColumns":"@1:1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,"}},
                {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_consulta_rel_proc_imp_grid}}}","currentRow":1,"currentControlName":"acao","displayedRowCount":4,"currentPage":1}}],
                "storageID":"{{{context.StorageId}}}"}
                """;

            var root = await PostAsync(context.Empresa, url, json_content);

            string? id = root["MD"]?
                .AsArray()
                .FirstOrDefault()?["UniqueID"]?
                .GetValue<string>()?
                .Split('#')
                .Last();

            url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/printDataManager?dataManagerId={id}&storageID={context.StorageId}";

            

            await BaixarArquivoAsync(context.Empresa, url, path);

            return new TaxApiResponse(true, "Relatório baixado com sucesso", context.Empresa);

        }
        #endregion

        #region PROGRAMAR JOB IMPORTACAO

        public static async Task<TaxApiResponse> ProgramarJob(string empresa, ParametrosJobImportacao parametros, IProgress<Progresso>? progresso = null)
        {
            try
            {
                string modulo = "JOB SERVIDOR";

                var context = GetContext(empresa);
                context.TelaAtual = null;

                if (string.IsNullOrEmpty(Config.Cookie))
                    throw new ArgumentException("Cookie não encontrado!");

                if (string.IsNullOrEmpty(context.StorageId) || context.Modulo != modulo)
                {
                    await ObterStorageId(context);
                    if (string.IsNullOrEmpty(context.StorageId)) return new TaxApiResponse(false, "Falha ao obter StorageId", context.Empresa);

                    progresso?.Report(new Progresso($"Programando job {context.Empresa}", 5));

                
                    await SelecionaEmpresaEModulo(context, modulo);
                    if (string.IsNullOrEmpty(context.StorageId))
                        return new TaxApiResponse(false, "Falha ao selecionar empresa e módulo", context.Empresa);

                    progresso?.Report(new Progresso($"Programando job {context.Empresa}", 10));

                    await PrepararAmbienteJobImportacao(context);
                }

                

                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 15));


                //ABRIR TELA JOB
                string url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm2/m_man_job_imp_safil/m_programa%C3%A7%C3%A3o0clicked";

                string json_content = $$$"""
                      {"vm":"a","menuPath":"Importação > Importação > Programação","moduleExe":"safil","commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}}],
                      "storageID":"{{{context.StorageId}}}"}
                    """;

                var root = await PostAsync(context.Empresa, url, json_content);
                context.TelaAtual = TelaTax.ProgramacaoJobImportacao;

                context.NewViews2 = root["VD"]?["NewViews"]?[0]?.GetValue<string>();
                context.DataManagerId = root["VD"]?["Commands"]?[0]?["parameters"]?["dataManagerId"]?.GetValue<string>();

                JsonObject obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "safil/safilcm3/d_prog_job_imp_uf_tab_taxone/d_prog_job_imp_uf_tab_taxone");
    
                context.d_prog_job_imp_uf_tab_taxone = obj?["UniqueID"]?.GetValue<string>();


                obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "safil/safilcm3/d_lis_arquivos_imp/d_lis_arquivos_imp");
                context.d_lis_arquivos_imp = obj?["UniqueID"]?.GetValue<string>();


                obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "safil/safilcm3/d_dddw_empresa_usuario/d_dddw_empresa_usuario") ;

                context.d_dddw_empresa_usuario = obj?["UniqueID"]?.GetValue<string>();


                obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "omssafil_safilcm2_m_man_job_imp_safil") ;

                context.omssafil_safilcm2_m_man_job_imp_safil = obj?["UniqueID"]?.GetValue<string>();


                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 20));

                

                //Clica no checkbox apenas tabelas carregadas
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonecbx_restringeclicked";

                json_content = $$$"""
                    {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil","dirty":{"cbx_restringe#{{{context.NewViews2}}}":{"checked":true}},
                    "commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},
                    {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_prog_job_imp_uf_tab_taxone}}}","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}},
                    {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lis_arquivos_imp}}}","currentRow":1,"currentControlName":"","displayedRowCount":450,"currentPage":1}}],
                    "storageID":"{{{context.StorageId}}}"}
                    """;

                await PostAsync(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 30));

                //Buscar tabelas disponíveis
                url = $"https://www.onesourcetax.com/amer1/oms-taxone-11/ws/dataManagerController/getDataBundlePage?count=44&dataManagerId={context.d_lis_arquivos_imp}&start=1";

                json_content = $$$"""
                    {"storageID":"{{{context.StorageId}}}"}
                    """;

                root = await PostAsync(context.Empresa, url, json_content);
                context.TelaAtual = TelaTax.ExecucaoJobImportacao;

                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 40));

                List<ArquivoImportacao> arquivos = new();

                int row = 0;
                foreach (JsonArray linha in root[3]!.AsArray())
                {
                    row++;

                    string nomeTabela = linha[4]!.GetValue<string>();

                    if (nomeTabela == "SAFX04"   || nomeTabela == "SAFX42" || nomeTabela == "SAFX43" ||
                       nomeTabela == "SAFX2013" )//|| nomeTabela == "SAFX431")
                    {

                        arquivos.Add(new ArquivoImportacao
                        {
                            GrupoArquivo = linha[1]!.GetValue<int>(),
                            NumeroArquivo = linha[2]!.GetValue<int>(),
                            // DescricaoArquivo = linha[3]!.GetValue<string>(),
                            NomeTabelaWork = linha[4]!.GetValue<string>(),
                             //QtdRegistros = linha[5]!.GetValue<int>(),
                            // IndAtoCotepe = linha[6]!.GetValue<string>(),
                            // IndEstabGrp = linha[7]!.GetValue<string>(),
                            // IndMultiLoad = linha[8]!.GetValue<string>()
                        });

                        //SELECIONAR CADA TABELA
                        url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonedw_arquivosclicked";

                        json_content = $$$"""
                            {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil",
                            "parameters":{"xpos":0,"ypos":0,"row":{{{row}}},"dwo":"descricao_arquivo#{{{context.d_lis_arquivos_imp}}}"},
                            "storageID":"{{{context.StorageId}}}"}
                            """;

                        root = await PostAsync(context.Empresa, url, json_content);

                    }
                }


                //CRIAR NUMERO JOB
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonecb_novoclicked";

                json_content = $$$"""
                      {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil","commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},
                      {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_prog_job_imp_uf_tab_taxone}}}","currentRow":0,"currentControlName":"","displayedRowCount":10,"currentPage":1}},
                      {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lis_arquivos_imp}}}","currentRow":1,"currentControlName":"","displayedRowCount":450,"currentPage":1}}],
                      "storageID":"{{{context.StorageId}}}"}
                    """;

                root = await PostAsync(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 45));

                obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["UniqueID"]?.ToString() == $"st_new_job#{context.NewViews2}")
    ;

                string numJob = obj?["text"]?.GetValue<string>();


                //Botão adicionar arquivos
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonecb_adicionaclicked";

                json_content = $$$"""
                    {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil",
                     "storageID":"{{{context.StorageId}}}"}
                    """;

                root = await PostAsync(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"Programando job {context.Empresa}",50));


                DateTime dataIni = new DateTime(1900, 01, 01);
                DateTime dataFim = DateTime.Today;
                string limpaTabela = "S";

                int codEmpresa = Empresa.GetCodEmpresa(context.Empresa);

                //Percorre todas as linhas setando os parametros
                for(int i = 1; i <= arquivos.Count; i++)
                {
                    string indLimitaPeriodo = "S";

                    if (arquivos[i - 1].NomeTabelaWork == "SAFX04" || arquivos[i - 1].NomeTabelaWork == "SAFX2013")
                        indLimitaPeriodo = "N";


                    url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/ResumeOperation/PerformMultiOperation";

                    json_content = $$$"""
                        {
                        "menuPath": "Importação > Importação > Programação",
                        "moduleExe": "safil",
                        "parameters": {
                        "targetName": "safil",
                        "args": [
                            [
                            "safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonedw_sheetitemfocuschanged",
                            "{\"vm\":\"{{{context.NewViews2}}}\",\"menuPath\":\"Importação > Importação > Programação\",\"moduleExe\":\"safil\",\"parameters\":{\"row\":{{{i}}},\"dwo\":\"data_fim#{{{context.d_prog_job_imp_uf_tab_taxone}}}\"},\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"currentRow\":{{{i}}},\"currentControlName\":\"data_fim\",\"displayedRowCount\":10,\"currentPage\":1}},{\"command\":\"UPDATE_BUNDLE_DELAYED\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"updatedRows\":[{{{i}}}],\"bundle\":[{\"0\":\"decimal(0)\",\"1\":\"decimal(0)\",\"2\":\"decimal(0)\",\"3\":\"char(3)\",\"4\":\"char(6)\",\"5\":\"datetime\",\"6\":\"datetime\",\"7\":\"decimal(0)\",\"8\":\"char(1)\",\"9\":\"datetime\",\"10\":\"datetime\",\"11\":\"char(1)\",\"12\":\"char(1)\",\"13\":\"char(1)\",\"14\":\"char(1)\",\"15\":\"char(1)\",\"16\":\"char(1)\",\"17\":\"char(1)\",\"18\":\"char(1)\",\"19\":\"char(1)\",\"20\":\"char(1)\",\"21\":\"char(1)\",\"22\":\"char(1)\",\"23\":\"char(9)\",\"24\":\"char(9)\",\"25\":\"char(3)\",\"26\":\"char(1)\",\"27\":\"number\"},{\"0\":\"compute_1\",\"1\":\"teste_empresa\"},[[{\"WM$%S\":2,\"WM$%CS\":\"0000000000000000000000000000\",\"computed\":{\"compute_1\":\"00{{{arquivos[i - 1].GrupoArquivo}}}0{{{arquivos[i - 1].NumeroArquivo}}}\",\"teste_empresa\":0}},{{{numJob}}},{{{arquivos[i - 1].GrupoArquivo}}},{{{arquivos[i - 1].NumeroArquivo}}},\"{{{codEmpresa}}}\",null,\"{{{dataIni.ToString("ddMMyyyy")}}}000000\",null,100,\"N\",null,null,\"P\",\"N\",\"N\",\"S\",\"{{{indLimitaPeriodo}}}\",null,\"N\",\"N\",\"N\",\"N\",\"N\",\"S\",null,null,\"{{{codEmpresa}}}\",\"{{{arquivos[i - 1].IndEstabGrp}}}\",0]],[\"num_job\",\"grupo_arquivo\",\"numero_arquivo\",\"cod_empresa\",\"cod_estab\",\"data_ini\",\"data_fim\",\"perc_erro\",\"ind_aborta_job\",\"dat_ini_exec\",\"dat_fim_exec\",\"import_status\",\"ind_drop_tab\",\"ind_periodo\",\"ind_sobrepor_reg\",\"ind_lim_periodo\",\"ind_ato_cotepe\",\"det_job_import_ind_log_x2013\",\"ind_valid_x2013\",\"ind_data_averb_x48\",\"ind_gera_x530\",\"ind_gera_x751\",\"ind_valid_cep_x04\",\"grupo_x188\",\"grupo_x189\",\"estabelecimento_cod_empresa\",\"ind_estab_grp\",\"protect\"]],\"dirtyColumns\":\"@{{{i}}}:6,\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lis_arquivos_imp}}}\",\"currentRow\":0,\"currentControlName\":\"\",\"displayedRowCount\":0,\"currentPage\":1}}]}",
                            "{{{context.NewViews2}}}",
                            "safil"
                            ]
                        ]
                        },
                        "commands": [
                        {
                            "command": "UPDATE_CURRENT_KEY",
                            "data": {
                            "key": "none"
                            }
                        },
                        {
                            "command": "UPDATE_DM_ROW_AND_COL",
                            "data": {
                            "dataManagerId": "{{{context.d_prog_job_imp_uf_tab_taxone}}}",
                            "currentRow": {{{i}}},
                            "currentControlName": "data_fim",
                            "displayedRowCount": 10,
                            "currentPage": 1
                            }
                        },
                        {
                            "command": "UPDATE_DM_ROW_AND_COL",
                            "data": {
                            "dataManagerId": "{{{context.d_lis_arquivos_imp}}}",
                            "currentRow": 0,
                            "currentControlName": "",
                            "displayedRowCount": 0,
                            "currentPage": 1
                            }
                        }
                        ],
                        "storageID": "{{{context.StorageId}}}"
                    }
                    """;

                    var rowOperationsBatch = JsonNode.Parse(json_content)!.AsObject();
                    var rowOperationArguments = rowOperationsBatch["parameters"]!["args"]!.AsArray();
                    string multiOperationUrl = url;

                    url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonedw_sheetitemchanged";

                    string dataIniPayload = $$$"""
                        {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil",
                        "parameters":{"row":{{{i}}},"dwo":"data_ini#{{{context.d_prog_job_imp_uf_tab_taxone}}}",
                        "data":"{{{dataIni.ToString("yyyy-MM-dd 00:00:00:000000")}}}"},
                        "storageID":"{{{context.StorageId}}}"}
                        """;

                    //datafim
                    json_content = $$$"""
                        {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil",
                        "parameters":{"row":{{{i}}},"dwo":"data_fim#{{{context.d_prog_job_imp_uf_tab_taxone}}}",
                        "data":"{{{dataFim.ToString("yyyy-MM-dd 00:00:00:000000")}}}"},"commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},
                        {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_prog_job_imp_uf_tab_taxone}}}","currentRow":{{{i}}},"currentControlName":"data_fim","displayedRowCount":10,"currentPage":1}},
                        {"command":"UPDATE_BUNDLE_DELAYED","data":{"dataManagerId":"{{{context.d_prog_job_imp_uf_tab_taxone}}}","updatedRows":[{{{i}}}],"bundle":[{"0":"decimal(0)","1":"decimal(0)","2":"decimal(0)","3":"char(3)","4":"char(6)","5":"datetime","6":"datetime","7":"decimal(0)","8":"char(1)","9":"datetime","10":"datetime","11":"char(1)","12":"char(1)","13":"char(1)","14":"char(1)","15":"char(1)","16":"char(1)","17":"char(1)","18":"char(1)","19":"char(1)","20":"char(1)","21":"char(1)","22":"char(1)","23":"char(9)","24":"char(9)","25":"char(3)","26":"char(1)","27":"number"},{"0":"compute_1","1":"teste_empresa"},[[{"WM$%S":2,"WM$%CS":"0000000000000000000000000000",
                        "computed":{"compute_1":"00{{{arquivos[i-1].GrupoArquivo}}}0{{{arquivos[i-1].NumeroArquivo}}}","teste_empresa":0}},{{{numJob}}},{{{arquivos[i-1].GrupoArquivo}}},{{{arquivos[i-1].NumeroArquivo}}},"{{{codEmpresa}}}",null,"{{{dataIni.ToString("ddMMyyyy")}}}000000","{{{dataFim.ToString("ddMMyyyy")}}}000000",100,"N",null,null,"P","N","N","S","{{{indLimitaPeriodo}}}",null,"N","N","N","N","N","S",null,null,"{{{codEmpresa}}}","{{{arquivos[i - 1].IndEstabGrp}}}",0]],["num_job","grupo_arquivo","numero_arquivo","cod_empresa","cod_estab","data_ini","data_fim","perc_erro","ind_aborta_job","dat_ini_exec","dat_fim_exec","import_status","ind_drop_tab","ind_periodo","ind_sobrepor_reg","ind_lim_periodo","ind_ato_cotepe","det_job_import_ind_log_x2013","ind_valid_x2013","ind_data_averb_x48","ind_gera_x530","ind_gera_x751","ind_valid_cep_x04","grupo_x188","grupo_x189","estabelecimento_cod_empresa","ind_estab_grp","protect"]],"dirtyColumns":"@{{{i}}}:7,"}},{"command":"UPDATE_DM_ROW_AND_COL",
                        "data":{"dataManagerId":"{{{context.d_lis_arquivos_imp}}}","currentRow":{{{i-1}}},"currentControlName":"","displayedRowCount":0,"currentPage":1}}],
                        "storageID":"{{{context.StorageId}}}"}
                        """;

                    rowOperationArguments.Add(CreateMultiOperationArgument(url, dataIniPayload, context.NewViews2));
                    rowOperationArguments.Add(CreateMultiOperationArgument(url, json_content, context.NewViews2));
                    await PostAsyncNoResponse(context.Empresa, multiOperationUrl, rowOperationsBatch.ToJsonString());

                    //limpa tabela
                    json_content = $$$"""
                        {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil",
                        "parameters":{"row":{{{i}}},"dwo":"ind_drop_tab#{{{context.d_prog_job_imp_uf_tab_taxone}}}",
                        "data":"{{{limpaTabela}}}"},"commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},
                        {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_prog_job_imp_uf_tab_taxone}}}","currentRow":{{{i}}},"currentControlName":"ind_drop_tab","displayedRowCount":10,"currentPage":1}},
                        {"command":"UPDATE_BUNDLE_DELAYED","data":{"dataManagerId":"{{{context.d_prog_job_imp_uf_tab_taxone}}}","updatedRows":[{{{i}}}],"bundle":[{"0":"decimal(0)","1":"decimal(0)","2":"decimal(0)","3":"char(3)","4":"char(6)","5":"datetime","6":"datetime","7":"decimal(0)","8":"char(1)","9":"datetime","10":"datetime","11":"char(1)","12":"char(1)","13":"char(1)","14":"char(1)","15":"char(1)","16":"char(1)","17":"char(1)","18":"char(1)","19":"char(1)","20":"char(1)","21":"char(1)","22":"char(1)","23":"char(9)","24":"char(9)","25":"char(3)","26":"char(1)","27":"number"},{"0":"compute_1","1":"teste_empresa"},[[{"WM$%S":0,
                        "computed":{"compute_1":"00{{{arquivos[i-1].GrupoArquivo}}}0{{{arquivos[i-1].NumeroArquivo}}}","teste_empresa":0}},{{{numJob}}},{{{arquivos[i-1].GrupoArquivo}}},{{{arquivos[i-1].NumeroArquivo}}},"{{{codEmpresa}}}",null,"{{{dataIni.ToString("ddMMyyyy")}}}000000","{{{dataFim.ToString("ddMMyyyy")}}}000000",100,"N",null,null,"P","{{{limpaTabela}}}","N","S","{{{indLimitaPeriodo}}}",null,"N","N","N","N","N","S",null,null,"{{{codEmpresa}}}","{{{arquivos[i - 1].IndEstabGrp}}}",0]],["num_job","grupo_arquivo","numero_arquivo","cod_empresa","cod_estab","data_ini","data_fim","perc_erro","ind_aborta_job","dat_ini_exec","dat_fim_exec","import_status","ind_drop_tab","ind_periodo","ind_sobrepor_reg","ind_lim_periodo","ind_ato_cotepe","det_job_import_ind_log_x2013","ind_valid_x2013","ind_data_averb_x48","ind_gera_x530","ind_gera_x751","ind_valid_cep_x04","grupo_x188","grupo_x189","estabelecimento_cod_empresa","ind_estab_grp","protect"]],"dirtyColumns":"@{{{i}}}:13,"}},{"command":"UPDATE_DM_ROW_AND_COL",
                        "data":{"dataManagerId":"{{{context.d_lis_arquivos_imp}}}","currentRow":{{{i-1}}},"currentControlName":"","displayedRowCount":0,"currentPage":1}}],
                        "storageID":"{{{context.StorageId}}}"}
                        """;

                    string limpaTabelaPayload = json_content;

                    //limita periodo
                    json_content = $$$"""
                        {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil",
                        "parameters":{"row":{{{i}}},"dwo":"ind_periodo#{{{context.d_prog_job_imp_uf_tab_taxone}}}",
                        "data":"{{{limpaTabela}}}"},
                        "storageID":"{{{context.StorageId}}}"}
                        """;

                    var cleanupBatch = JsonNode.Parse(rowOperationsBatch.ToJsonString())!.AsObject();
                    var cleanupArguments = new JsonArray();
                    cleanupBatch["parameters"]!["args"] = cleanupArguments;
                    cleanupArguments.Add(CreateMultiOperationArgument(url, limpaTabelaPayload, context.NewViews2));
                    cleanupArguments.Add(CreateMultiOperationArgument(url, json_content, context.NewViews2));
                    await PostAsyncNoResponse(context.Empresa, multiOperationUrl, cleanupBatch.ToJsonString());

                    if (arquivos[i - 1].NomeTabelaWork == "SAFX04" || arquivos[i - 1].NomeTabelaWork == "SAFX2013")
                    {
                        url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/ResumeOperation/PerformMultiOperation";

                        //codestab
                        json_content = $$$"""
                            {
                              "menuPath": "Importação > Importação > Programação",
                              "moduleExe": "safil",
                              "parameters": {
                                "targetName": "safil",
                                "args": [
                                  [
                                    "safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonedw_sheetitemchanged",
                                    "{\"vm\":\"{{{context.NewViews2}}}\",\"menuPath\":\"Importação > Importação > Programação\",\"moduleExe\":\"safil\",\"parameters\":{\"row\":{{{i}}},\"dwo\":\"cod_estab#{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"data\":\"1\"},\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"currentRow\":{{{i}}},\"currentControlName\":\"cod_estab\",\"displayedRowCount\":10,\"currentPage\":1}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lis_arquivos_imp}}}\",\"currentRow\":{{{i}}},\"currentControlName\":\"\",\"displayedRowCount\":0,\"currentPage\":1}}]}",
                                    "{{{context.NewViews2}}}",
                                    "safil"
                                  ],
                                  [
                                    "/dataManagerController/forceBundleUpdate",
                                    "{\"menuPath\":\"Importação > Importação > Programação\",\"moduleExe\":\"safil\",\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"currentRow\":{{{i}}},\"currentControlName\":\"cod_estab\",\"displayedRowCount\":10,\"currentPage\":1}},{\"command\":\"UPDATE_BUNDLE\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"updatedRows\":[{{{i}}}],\"bundle\":[{\"0\":\"decimal(0)\",\"1\":\"decimal(0)\",\"2\":\"decimal(0)\",\"3\":\"char(3)\",\"4\":\"char(6)\",\"5\":\"datetime\",\"6\":\"datetime\",\"7\":\"decimal(0)\",\"8\":\"char(1)\",\"9\":\"datetime\",\"10\":\"datetime\",\"11\":\"char(1)\",\"12\":\"char(1)\",\"13\":\"char(1)\",\"14\":\"char(1)\",\"15\":\"char(1)\",\"16\":\"char(1)\",\"17\":\"char(1)\",\"18\":\"char(1)\",\"19\":\"char(1)\",\"20\":\"char(1)\",\"21\":\"char(1)\",\"22\":\"char(1)\",\"23\":\"char(9)\",\"24\":\"char(9)\",\"25\":\"char(3)\",\"26\":\"char(1)\",\"27\":\"number\"},{\"0\":\"compute_1\",\"1\":\"teste_empresa\"},[[{\"WM$%S\":2,\"WM$%CS\":\"0000000000000000000000000000\",\"computed\":{\"compute_1\":\"00{{{arquivos[i - 1].GrupoArquivo}}}0{{{arquivos[i - 1].NumeroArquivo}}}\",\"teste_empresa\":0}},{{{numJob}}},{{{arquivos[i - 1].GrupoArquivo}}},{{{arquivos[i - 1].NumeroArquivo}}},\"{{{codEmpresa}}}\",\"1\",null,null,100,\"N\",null,null,\"P\",\"N\",\"N\",\"S\",\"{{{indLimitaPeriodo}}}\",null,\"N\",\"N\",\"N\",\"N\",\"N\",\"S\",null,null,\"{{{codEmpresa}}}\",\"{{{arquivos[i - 1].IndEstabGrp}}}\",0]],[\"num_job\",\"grupo_arquivo\",\"numero_arquivo\",\"cod_empresa\",\"cod_estab\",\"data_ini\",\"data_fim\",\"perc_erro\",\"ind_aborta_job\",\"dat_ini_exec\",\"dat_fim_exec\",\"import_status\",\"ind_drop_tab\",\"ind_periodo\",\"ind_sobrepor_reg\",\"ind_lim_periodo\",\"ind_ato_cotepe\",\"det_job_import_ind_log_x2013\",\"ind_valid_x2013\",\"ind_data_averb_x48\",\"ind_gera_x530\",\"ind_gera_x751\",\"ind_valid_cep_x04\",\"grupo_x188\",\"grupo_x189\",\"estabelecimento_cod_empresa\",\"ind_estab_grp\",\"protect\"]],\"dirtyColumns\":\"@{{{i}}}:5,\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lis_arquivos_imp}}}\",\"currentRow\":0,\"currentControlName\":\"\",\"displayedRowCount\":0,\"currentPage\":1}}]}",
                                    null
                                  ],
                                  [
                                    "safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonedw_sheetitemfocuschanged",
                                    "{\"vm\":\"{{{context.NewViews2}}}\",\"menuPath\":\"Importação > Importação > Programação\",\"moduleExe\":\"safil\",\"parameters\":{\"row\":{{{i}}},\"dwo\":\"data_fim#{{{context.d_prog_job_imp_uf_tab_taxone}}}\"},\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"currentRow\":{{{i}}},\"currentControlName\":\"data_fim\",\"displayedRowCount\":10,\"currentPage\":1}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lis_arquivos_imp}}}\",\"currentRow\":0,\"currentControlName\":\"\",\"displayedRowCount\":0,\"currentPage\":1}}]}",
                                    "{{{context.NewViews2}}}",
                                    "safil"
                                  ]
                                ]
                              },
                              "storageID": "{{{context.StorageId}}}"
                            }
                            """;

                        await PostAsyncNoResponse(context.Empresa, url, json_content);
                    }

                    if (arquivos[i-1].NomeTabelaWork == "SAFX04")
                    {
                        url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/ResumeOperation/PerformMultiOperation";

                        //valida cep
                        json_content = $$$"""
                              {
                              "menuPath": "Importação > Importação > Programação",
                              "moduleExe": "safil",
                              "parameters": {
                                "targetName": "safil",
                                "args": [
                                  [
                                    "safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonedw_sheetclicked",
                                    "{\"vm\":\"{{{context.NewViews2}}}\",\"menuPath\":\"Importação > Importação > Programação\",\"moduleExe\":\"safil\",\"parameters\":{\"ypos\":0,\"row\":1,\"dwo\":\"ind_valid_cep_x04#{{{context.d_prog_job_imp_uf_tab_taxone}}}\"},\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lis_arquivos_imp}}}\",\"currentRow\":1,\"currentControlName\":\"\",\"displayedRowCount\":446,\"currentPage\":1}}]}",
                                    "{{{context.NewViews2}}}",
                                    "safil"
                                  ],
                                  [
                                    "safilcm3/w_prog_job_imp_taxone/safilcm3w_prog_job_imp_taxonedw_sheetitemchanged",
                                    "{\"vm\":\"{{{context.NewViews2}}}\",\"menuPath\":\"Importação > Importação > Programação\",\"moduleExe\":\"safil\",\"parameters\":{\"row\":1,\"dwo\":\"ind_valid_cep_x04#{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"data\":\"N\"},\"commands\":[{\"command\":\"UPDATE_CURRENT_KEY\",\"data\":{\"key\":\"none\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"currentRow\":1,\"currentControlName\":\"ind_valid_cep_x04\",\"displayedRowCount\":10,\"currentPage\":1}},{\"command\":\"UPDATE_BUNDLE_DELAYED\",\"data\":{\"dataManagerId\":\"{{{context.d_prog_job_imp_uf_tab_taxone}}}\",\"updatedRows\":[{{{i}}}],\"bundle\":[{\"0\":\"decimal(0)\",\"1\":\"decimal(0)\",\"2\":\"decimal(0)\",\"3\":\"char(3)\",\"4\":\"char(6)\",\"5\":\"datetime\",\"6\":\"datetime\",\"7\":\"decimal(0)\",\"8\":\"char(1)\",\"9\":\"datetime\",\"10\":\"datetime\",\"11\":\"char(1)\",\"12\":\"char(1)\",\"13\":\"char(1)\",\"14\":\"char(1)\",\"15\":\"char(1)\",\"16\":\"char(1)\",\"17\":\"char(1)\",\"18\":\"char(1)\",\"19\":\"char(1)\",\"20\":\"char(1)\",\"21\":\"char(1)\",\"22\":\"char(1)\",\"23\":\"char(9)\",\"24\":\"char(9)\",\"25\":\"char(3)\",\"26\":\"char(1)\",\"27\":\"number\"},{\"0\":\"compute_1\",\"1\":\"teste_empresa\"},[[{\"WM$%S\":0,\"computed\":{\"compute_1\":\"00{{{arquivos[i - 1].GrupoArquivo}}}0{{{arquivos[i - 1].NumeroArquivo}}}\",\"teste_empresa\":0}},{{{numJob}}},{{{arquivos[i - 1].GrupoArquivo}}},{{{arquivos[i - 1].NumeroArquivo}}},\"{{{codEmpresa}}}\",\"1\",\"{{{dataIni.ToString("ddMMyyyy")}}}000000\",\"{{{dataFim.ToString("ddMMyyyy")}}}000000\",100,\"N\",null,null,\"P\",\"N\",\"N\",\"S\",\"N\",\"S\",\"N\",\"N\",\"N\",\"N\",\"N\",\"{{{indLimitaPeriodo}}}\",null,null,\"{{{codEmpresa}}}\",\"{{{arquivos[i - 1].IndEstabGrp}}}\",0]],[\"num_job\",\"grupo_arquivo\",\"numero_arquivo\",\"cod_empresa\",\"cod_estab\",\"data_ini\",\"data_fim\",\"perc_erro\",\"ind_aborta_job\",\"dat_ini_exec\",\"dat_fim_exec\",\"import_status\",\"ind_drop_tab\",\"ind_periodo\",\"ind_sobrepor_reg\",\"ind_lim_periodo\",\"ind_ato_cotepe\",\"det_job_import_ind_log_x2013\",\"ind_valid_x2013\",\"ind_data_averb_x48\",\"ind_gera_x530\",\"ind_gera_x751\",\"ind_valid_cep_x04\",\"grupo_x188\",\"grupo_x189\",\"estabelecimento_cod_empresa\",\"ind_estab_grp\",\"protect\"]],\"dirtyColumns\":\"@1:23,\"}},{\"command\":\"UPDATE_DM_ROW_AND_COL\",\"data\":{\"dataManagerId\":\"{{{context.d_lis_arquivos_imp}}}\",\"currentRow\":1,\"currentControlName\":\"\",\"displayedRowCount\":446,\"currentPage\":1}}]}",
                                    "{{{context.NewViews2}}}",
                                    "safil"
                                  ]
                                ]
                              },
                              "commands": [
                                {
                                  "command": "UPDATE_CURRENT_KEY",
                                  "data": {
                                    "key": "none"
                                  }
                                },
                                {
                                  "command": "UPDATE_DM_ROW_AND_COL",
                                  "data": {
                                    "dataManagerId": "{{{context.d_lis_arquivos_imp}}}",
                                    "currentRow": {{{i}}},
                                    "currentControlName": "",
                                    "displayedRowCount": 446,
                                    "currentPage": 1
                                  }
                                }
                              ],
                              "storageID": "{{{context.StorageId}}}"
                            }
                            """;

                        await PostAsyncNoResponse(context.Empresa, url, json_content);
                    }
                }

                //salvar
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm2/m_man_job_imp_safil/m_graclicked";

                json_content = $$$"""
                    {"vm":"{{{context.omssafil_safilcm2_m_man_job_imp_safil}}}","menuPath":"Importação > Importação > Programação","moduleExe":"safil","commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}},
                    {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_prog_job_imp_uf_tab_taxone}}}","currentRow":1,"currentControlName":"ind_drop_tab","displayedRowCount":10,"currentPage":1}},
                    {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_lis_arquivos_imp}}}","currentRow":0,"currentControlName":"","displayedRowCount":0,"currentPage":1}}],
                    "storageID":"{{{context.StorageId}}}"}

                    """;
                root = await PostAsync(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 70));

                string mensagem = root["VD"]?[0]?[0]?[0]?[0]?.GetValue<string>();

                if (mensagem != "Dados atualizados com sucesso.")
                    return new TaxApiResponse(false, $"Falha ao programar JOB: {mensagem}", context.Empresa);

                //Tela de execução
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm2/m_mdi_safil/m_execu%C3%A7%C3%A3oclicked";

                json_content = $$$"""
                    {"vm":"a","menuPath":"Importação > Importação > Execução","moduleExe":"safil","commands":[{"command":"UPDATE_CURRENT_KEY","data":{"key":"none"}}],
                    "storageID":"{{{context.StorageId}}}"}
                    """;
                root = await PostAsync(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 80));

                context.NewViews2 = root["VD"]?["NewViews"]?[0]?.GetValue<string>();

                obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "uo_parametros");

                context.uo_parametros = obj?["UniqueID"]?.GetValue<string>();

                context.DataManagerId = root["VD"]?["Commands"]?[0]?["parameters"]?["dataManagerId"]?.GetValue<string>();

                obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "genericas/safobfw/d_lib_proc_processos/d_lib_proc_processos");

                context.d_lib_proc_processos = obj?["UniqueID"]?.GetValue<string>();

                obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "genericas/safobfw/d_lib_proc_lista_arquivos/d_lib_proc_lista_arquivos");


                context.d_lib_proc_lista_arquivos = obj?["UniqueID"]?.GetValue<string>();
                    
                 obj = root["MD"]!.AsArray()
                            .OfType<JsonObject>()
                            .FirstOrDefault(o =>
                                o["name"]?.ToString() == "safil/safilcm2/d_prog_job_imp_frmwk/d_prog_job_imp_frmwk");

                context.d_prog_job_imp_frmwk = obj?["UniqueID"]?.GetValue<string>();
                                    
                    
                obj = root["MD"]!.AsArray()
                        .OfType<JsonObject>()
                        .FirstOrDefault(o =>
                            o["name"]?.ToString() == "genericas/safobfw/dd_lib_proc_numeric/dd_lib_proc_numeric");

                context.dd_lib_proc_numeric = obj?["UniqueID"]?.GetValue<string>();

                obj = root["MD"]!.AsArray()
                        .OfType<JsonObject>()
                        .FirstOrDefault(o =>
                            o["name"]?.ToString() == "genericas/safobfw/d_lib_proc_par_header/d_lib_proc_par_header");

                context.d_lib_proc_par_header = obj?["UniqueID"]?.GetValue<string>();

                //Selecionar job
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safobfw/uo_lib_proc_parametros/safobfwuo_lib_proc_parametrosdw_parametrositemchanged";

                json_content = $$$"""
                    {"vm":"{{{context.uo_parametros}}}","menuPath":"Importação > Importação > Execução","moduleExe":"safil",
                    "parameters":{"row":1,"dwo":"col1#{{{context.DataManagerId}}}","data":{{{numJob}}}},"
                    commands":[
                        {"command":"UPDATE_BUNDLE_CURRENT_ROW_DELAYED","data":{"dataManagerId":"{{{context.DataManagerId}}}","bundle":[{"0":"number"},{},[[{"WM$%S":3,"WM$%CS":"1","computed":{}},{{{numJob}}}]],["col1"]],
                        "updatedColumns":[1]}},{"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.d_prog_job_imp_frmwk}}}","currentRow":0,"currentControlName":"","displayedRowCount":0,"currentPage":1}},
                    {"command":"UPDATE_DM_ROW_AND_COL","data":{"dataManagerId":"{{{context.dd_lib_proc_numeric}}}","currentRow":1,"currentControlName":"descricao","displayedRowCount":124,"currentPage":1}}],
                    "storageID":"{{{context.StorageId}}}"}
                    """;

                await PostAsyncNoResponse(context.Empresa, url, json_content);

                progresso?.Report(new Progresso($"Programando job {context.Empresa}", 90));

                //botao executa
                url = "https://www.onesourcetax.com/amer1/oms-taxone-11/ws/safilcm2/w_lib_proc_safil_imp_online/safilcm2w_lib_proc_safil_imp_onlinetab_frameworktabpage_parametrosdw_parametros_headerbuttonclicked";

                json_content = $$$"""
                    {"vm":"{{{context.NewViews2}}}","menuPath":"Importação > Importação > Execução","moduleExe":"safil",
                    "parameters":{"row":1,"dwo":"pb_executar#{{{context.d_lib_proc_par_header}}}"},
                    "storageID":"{{{context.StorageId}}}"}
                    """;
                root = await PostAsync(context.Empresa, url, json_content);

                mensagem = root[2]?[0]?[0]?[0]?[0].GetValue<string>();


                return new TaxApiResponse(true, mensagem, context.Empresa);

            }
            catch (Exception ex)
            {
                GetContext(empresa).TelaAtual = null;
                throw new InvalidOperationException($"Falha ao programar JOB: {ex.Message}", ex);
            }
            finally
            {
                progresso?.Report(new Progresso($"Programando job {empresa}", 100));
            }
        }


        #endregion

    }
}