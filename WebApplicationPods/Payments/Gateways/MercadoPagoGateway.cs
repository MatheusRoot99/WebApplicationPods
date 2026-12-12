using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using WebApplicationPods.Data;
using WebApplicationPods.Enum;
using WebApplicationPods.Models;
using WebApplicationPods.Payments.Options;
using WebApplicationPods.Utils;

namespace WebApplicationPods.Payments.Gateways
{
    public class MercadoPagoGateway : IPaymentGateway
    {
        private readonly HttpClient _http;
        private readonly BancoContext _db;
        private readonly IWebHostEnvironment _env;
        private readonly IConfiguration _cfg;

        public string Provider => "MercadoPago";

        public MercadoPagoGateway(
            HttpClient http,
            BancoContext db,
            IWebHostEnvironment env,
            IConfiguration cfg)
        {
            _http = http;
            _db = db;
            _env = env;
            _cfg = cfg;
        }

        // ==========================================
        // CREDENCIAIS DA LOJA
        // ==========================================

        private async Task<MercadoPagoOptions>
            ObterCredenciaisAsync(
                int lojaId,
                CancellationToken cancellationToken = default)
        {
            if (!_env.IsDevelopment() ||
                !_cfg.GetValue<bool>("Payments:EnablePixSandbox"))
            {
                throw new InvalidOperationException(
                    "Pagamento online indisponível.");
            }

            if (lojaId <= 0)
            {
                throw new InvalidOperationException(
                    "Loja do pagamento não identificada.");
            }

            var loja = await _db.Lojas
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.Id == lojaId && x.Ativa,
                    cancellationToken);

            if (loja?.DonoUserId == null)
            {
                throw new InvalidOperationException(
                    "A loja não possui responsável financeiro.");
            }

            var donoValido = await _db.Users.AnyAsync(
                u => u.Id == loja.DonoUserId.Value &&
                     u.LojaId == lojaId,
                cancellationToken);

            if (!donoValido)
            {
                throw new InvalidOperationException(
                    "Vínculo financeiro da loja inválido.");
            }

            var configuracao =
                await _db.MerchantPaymentConfigs
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        x => x.UserId == loja.DonoUserId.Value &&
                             x.Provider == "MercadoPago",
                        cancellationToken);

            if (configuracao == null ||
                string.IsNullOrWhiteSpace(configuracao.ConfigJson))
            {
                throw new InvalidOperationException(
                    "Mercado Pago não configurado para esta loja.");
            }

            var credenciais =
                JsonSerializer.Deserialize<MercadoPagoOptions>(
                    configuracao.ConfigJson);

            // Proteção temporária:
            // permite exclusivamente credenciais TEST.

            if (credenciais == null ||
                string.IsNullOrWhiteSpace(credenciais.AccessToken) ||
                !credenciais.AccessToken.StartsWith(
                    "TEST-",
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Configure uma credencial de teste do Mercado Pago.");
            }

            return credenciais;
        }

        // ==========================================
        // REFERÊNCIA EXTERNA DO PEDIDO
        // ==========================================

        private static string ObterReferencia(PedidoModel pedido)
        {
            if (pedido.Id <= 0 ||
                pedido.LojaId <= 0 ||
                !Guid.TryParse(
                    pedido.CodigoTransacao,
                    out var transacao))
            {
                throw new InvalidOperationException(
                    "Referência do pedido inválida.");
            }

            return FormattableString.Invariant(
                $"pods-{pedido.LojaId}-{pedido.Id}-{transacao:N}");
        }

        // ==========================================
        // VALOR ESPERADO
        // ==========================================

        public static decimal ObterValorEsperado(
            PedidoModel pedido)
        {
            if (pedido.ValorTotal < 0 ||
                pedido.TaxaEntrega < 0)
            {
                throw new InvalidOperationException(
                    "Valor do pedido inválido.");
            }

            return Math.Round(
                pedido.ValorTotal + pedido.TaxaEntrega,
                2,
                MidpointRounding.AwayFromZero);
        }

        // ==========================================
        // CRIAR PIX
        // ==========================================

        public async Task<PixInitResult> CreatePixAsync(
            PedidoModel pedido,
            decimal amount)
        {
            if (pedido.IsDeleted ||
                amount <= 0 ||
                amount != ObterValorEsperado(pedido))
            {
                throw new InvalidOperationException(
                    "Valor de cobrança inválido.");
            }

            if (!string.Equals(
                    pedido.MetodoPagamento,
                    "Pix",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "O pedido não utiliza pagamento PIX.");
            }

            var credenciais =
                await ObterCredenciaisAsync(pedido.LojaId);

            var cliente = pedido.Cliente;

            // Não utilizar CPF ou e-mail fictícios
            // como fallback automático.

            if (cliente == null ||
                string.IsNullOrWhiteSpace(cliente.Email) ||
                !new EmailAddressAttribute()
                    .IsValid(cliente.Email) ||
                !CpfValidator.EhCpfValido(cliente.Cpf))
            {
                throw new InvalidOperationException(
                    "Confira o CPF e o e-mail do cliente.");
            }

            var referencia = ObterReferencia(pedido);

            // Chave estável para a mesma tentativa de cobrança.
            // Não gerar um Guid diferente a cada requisição.

            var idempotencyKey =
                Guid.Parse(pedido.CodigoTransacao).ToString("N");

            var body = new
            {
                transaction_amount = amount,

                description = $"Pedido #{pedido.Id}",

                payment_method_id = "pix",

                external_reference = referencia,

                payer = new
                {
                    email = cliente.Email,

                    identification = new
                    {
                        type = "CPF",
                        number = cliente.Cpf
                    }
                }
            };

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://api.mercadopago.com/v1/payments");

            request.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer",
                    credenciais.AccessToken);

            request.Headers.Add(
                "X-Idempotency-Key",
                idempotencyKey);

            request.Content = JsonContent.Create(body);

            using var response =
                await _http.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Mercado Pago recusou a criação do PIX. " +
                    $"HTTP {(int)response.StatusCode}.");
            }

            using var stream =
                await response.Content.ReadAsStreamAsync();

            using var document =
                await JsonDocument.ParseAsync(stream);

            var root = document.RootElement;

            var providerId = LerTexto(root, "id");

            if (!IdPagamentoValido(providerId) ||
                LerTexto(root, "external_reference") != referencia ||
                LerTexto(root, "payment_method_id") != "pix" ||
                LerTexto(root, "currency_id") != "BRL" ||
                LerDecimal(root, "transaction_amount") != amount ||
                !PagamentoDeTeste(root))
            {
                throw new InvalidOperationException(
                    "O retorno da cobrança não corresponde ao pedido.");
            }

            if (!root.TryGetProperty(
                    "point_of_interaction", out var interaction) ||
                !interaction.TryGetProperty(
                    "transaction_data", out var transactionData))
            {
                throw new InvalidOperationException(
                    "Dados do QR Code não encontrados.");
            }

            var qrCode =
                LerTexto(transactionData, "qr_code");

            if (string.IsNullOrWhiteSpace(qrCode))
            {
                throw new InvalidOperationException(
                    "O provedor não retornou um PIX válido.");
            }

            return new PixInitResult
            {
                ProviderPaymentId = providerId,
                QrData = qrCode,
                QrBase64Png = LerTexto(
                    transactionData,
                    "qr_code_base64")
            };
        }

        // ==========================================
        // CONFERIR PAGAMENTO REAL NO MERCADO PAGO
        // ==========================================

        public async Task<PixConferenciaResult>
            ConferirPixAsync(
                PaymentModel pagamento,
                PedidoModel pedido,
                CancellationToken cancellationToken = default)
        {
            if (pagamento.PedidoId != pedido.Id ||
                pagamento.Metodo != PaymentMethod.Pix ||
                pagamento.Provider != Provider ||
                pedido.IsDeleted ||
                !string.Equals(
                    pedido.MetodoPagamento,
                    "Pix",
                    StringComparison.OrdinalIgnoreCase) ||
                !IdPagamentoValido(
                    pagamento.ProviderPaymentId))
            {
                return new PixConferenciaResult(
                    false,
                    false,
                    "",
                    "Pagamento local inválido.");
            }

            var valorEsperado =
                ObterValorEsperado(pedido);

            if (valorEsperado <= 0 ||
                pagamento.Amount != valorEsperado)
            {
                return new PixConferenciaResult(
                    false,
                    false,
                    "",
                    "Valor local divergente.");
            }

            var credenciais =
                await ObterCredenciaisAsync(
                    pedido.LojaId,
                    cancellationToken);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                "https://api.mercadopago.com/v1/payments/" +
                Uri.EscapeDataString(
                    pagamento.ProviderPaymentId));

            request.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer",
                    credenciais.AccessToken);

            using var response =
                await _http.SendAsync(
                    request,
                    cancellationToken);

            response.EnsureSuccessStatusCode();

            using var stream =
                await response.Content.ReadAsStreamAsync(
                    cancellationToken);

            using var document =
                await JsonDocument.ParseAsync(
                    stream,
                    cancellationToken: cancellationToken);

            var root = document.RootElement;

            var status = LerTexto(root, "status");

            if (LerTexto(root, "id") !=
                    pagamento.ProviderPaymentId ||

                LerTexto(root, "external_reference") !=
                    ObterReferencia(pedido) ||

                LerTexto(root, "currency_id") != "BRL" ||

                LerTexto(root, "payment_method_id") != "pix" ||

                LerDecimal(root, "transaction_amount") !=
                    valorEsperado ||

                LerDecimal(root, "transaction_amount_refunded") != 0m ||

                !PagamentoDeTeste(root))
            {
                return new PixConferenciaResult(
                    false,
                    false,
                    status,
                    "Os dados financeiros não correspondem ao pedido.");
            }

            var aprovado = string.Equals(
                status,
                "approved",
                StringComparison.Ordinal);

            return new PixConferenciaResult(
                true,
                aprovado,
                status,
                aprovado
                    ? "Pagamento conferido no Mercado Pago."
                    : "Pagamento ainda não aprovado.");
        }

        // ==========================================
        // CARTÕES ONLINE DESABILITADOS
        // ==========================================

        public Task<CardInitResult> CreateCardPaymentAsync(
            PedidoModel pedido,
            PaymentMethod method,
            decimal amount)
        {
            return Task.FromException<CardInitResult>(
                new NotSupportedException(
                    "Pagamento online por cartão indisponível."));
        }

        public Task<ConfirmCardResult> ConfirmCardPaymentAsync(
            string providerPaymentId,
            string clientPayloadJson)
        {
            return Task.FromResult(
                new ConfirmCardResult
                {
                    Success = false,
                    FailureReason =
                        "Pagamento online por cartão indisponível."
                });
        }

        // ==========================================
        // BLOQUEAR CONTRATOS ANTIGOS INSEGUROS
        // ==========================================

        public Task<PaymentStatus> GetStatusAsync(
            string providerPaymentId)
        {
            return Task.FromException<PaymentStatus>(
                new NotSupportedException(
                    "Utilize a conferência vinculada ao pedido."));
        }

        public Task<(
            string providerPaymentId,
            PaymentStatus newStatus,
            decimal? paidAmount,
            string extra)> HandleWebhookAsync(HttpRequest request)
        {
            throw new NotSupportedException(
                "Webhook aguardando integração segura.");
        }

        public Task<string> CreateCheckoutAsync(
            ClaimsPrincipal user,
            CheckoutRequest req)
        {
            return Task.FromException<string>(
                new NotSupportedException(
                    "Checkout hospedado indisponível."));
        }

        // ==========================================
        // HELPERS
        // ==========================================

        private static bool IdPagamentoValido(string id)
        {
            return long.TryParse(
                id,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var valor) && valor > 0;
        }

        private static string LerTexto(
            JsonElement root,
            string propriedade)
        {
            if (!root.TryGetProperty(
                    propriedade, out var valor))
            {
                return string.Empty;
            }

            return valor.ValueKind switch
            {
                JsonValueKind.String =>
                    valor.GetString() ?? "",

                JsonValueKind.Number =>
                    valor.GetRawText(),

                _ => ""
            };
        }

        private static decimal? LerDecimal(
            JsonElement root,
            string propriedade)
        {
            var texto = LerTexto(root, propriedade);

            return decimal.TryParse(
                texto,
                NumberStyles.AllowDecimalPoint |
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var valor)
                ? valor
                : null;
        }

        private static bool PagamentoDeTeste(
            JsonElement root)
        {
            return root.TryGetProperty(
                       "live_mode", out var liveMode) &&
                   liveMode.ValueKind == JsonValueKind.False;
        }
    }
}
