using System.Net;
using System.Text;
using System.Text.Json;

namespace TaxZone.Services
{
    public static class TaxFastLogin
    {
        private static readonly Uri SignInUri = new("https://www.onesourcetax.com/amer1/home-login/api/auth/signin");
        private static readonly Uri StorageUri = new("https://www.onesourcetax.com/amer1/oms-taxone-11/ws/configuration/storageID");

        public static async Task<string> GetCookieAsync(string usuario, string senha)
        {
            var cookies = await LoginAsync(usuario, senha);
            return cookies.GetCookieHeader(StorageUri);
        }

        internal static async Task<CookieContainer> LoginAsync(string usuario, string senha)
        {
            if (string.IsNullOrWhiteSpace(usuario) || string.IsNullOrEmpty(senha))
                throw new ArgumentException("Informe o usuário e a senha do Tax nas credenciais.");

            var cookies = new CookieContainer();
            using var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                CookieContainer = cookies,
                AutomaticDecompression = DecompressionMethods.All
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

            var identifierPage = await SendFormAsync(client, SignInUri, new()
            {
                ["uid"] = "",
                ["homeFirm"] = "",
                ["authToken"] = "",
                ["isCiam"] = "true"
            });
            CheckPage(identifierPage, "auth.thomsonreuters.com", "/u/login/identifier");

            var passwordPage = await SendFormAsync(client, identifierPage, new()
            {
                ["state"] = GetState(identifierPage),
                ["username"] = usuario.Trim(),
                ["js-available"] = "true",
                ["webauthn-available"] = "true",
                ["is-brave"] = "false",
                ["webauthn-platform-available"] = "true",
                ["action"] = "default"
            });
            CheckPage(passwordPage, "auth.thomsonreuters.com", "/u/login/password");

            var finalPage = await SendFormAsync(client, passwordPage, new()
            {
                ["state"] = GetState(passwordPage),
                ["username"] = usuario.Trim(),
                ["password"] = senha,
                ["action"] = "default"
            });
            if (!string.Equals(finalPage.Host, "www.onesourcetax.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("O login rápido não foi concluído. Confira as credenciais ou use o login normal.");

            using var request = new HttpRequestMessage(HttpMethod.Post, StorageUri);
            ApiTax.AddTaxHeaders(request, "EMR");
            request.Content = new StringContent("{\"storageID\":\"\"}", Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (!document.RootElement.TryGetProperty("storageID", out var storageId)
                || storageId.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(storageId.GetString()))
                throw new InvalidOperationException("A sessão foi autenticada, mas o Tax One não retornou um storageID válido.");

            string cookie = cookies.GetCookieHeader(StorageUri);
            if (string.IsNullOrWhiteSpace(cookie))
                throw new InvalidOperationException("O login rápido não retornou cookies para o Tax One.");
            return cookies;
        }

        private static async Task<Uri> SendFormAsync(HttpClient client, Uri uri, Dictionary<string, string> fields)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new FormUrlEncodedContent(fields)
            };
            using var response = await client.SendAsync(request);
            return await FollowRedirectsAsync(client, uri, response);
        }

        private static async Task<Uri> FollowRedirectsAsync(HttpClient client, Uri uri, HttpResponseMessage initialResponse)
        {
            HttpResponseMessage response = initialResponse;
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    if (response.IsSuccessStatusCode)
                        return uri;

                    if (response.StatusCode is not (HttpStatusCode.MovedPermanently
                        or HttpStatusCode.Redirect or HttpStatusCode.SeeOther)
                        || response.Headers.Location == null)
                        throw new InvalidOperationException($"O login rápido recebeu uma resposta inesperada ({(int)response.StatusCode}).");

                    uri = new Uri(uri, response.Headers.Location);
                    if (uri.Scheme != Uri.UriSchemeHttps
                        || (!string.Equals(uri.Host, "www.onesourcetax.com", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(uri.Host, "auth.thomsonreuters.com", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("O login rápido recebeu um redirecionamento para um endereço inesperado.");

                    if (!ReferenceEquals(response, initialResponse))
                        response.Dispose();
                    response = await client.GetAsync(uri);
                }
                throw new InvalidOperationException("O login rápido excedeu o limite de redirecionamentos.");
            }
            finally
            {
                if (!ReferenceEquals(response, initialResponse))
                    response.Dispose();
            }
        }

        private static void CheckPage(Uri uri, string host, string path)
        {
            if (!string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(uri.AbsolutePath, path, StringComparison.Ordinal))
                throw new InvalidOperationException("O login rápido encontrou uma etapa inesperada. Use o login normal.");
        }

        private static string GetState(Uri uri)
        {
            var values = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Split('=', 2))
                .Where(part => part.Length == 2 && part[0] == "state")
                .Select(part => WebUtility.UrlDecode(part[1]))
                .ToArray();
            if (values.Length != 1 || string.IsNullOrEmpty(values[0]))
                throw new InvalidOperationException("O login rápido não encontrou o estado da autenticação.");
            return values[0];
        }
    }
}
