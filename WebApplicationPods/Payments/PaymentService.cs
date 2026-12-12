using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using WebApplicationPods.Data;
using WebApplicationPods.Enum;
using WebApplicationPods.Hubs;
using WebApplicationPods.Models;
using WebApplicationPods.Repository.Interface;
using WebApplicationPods.Services.Interface;

namespace WebApplicationPods.Payments
{
    public class PaymentService : IPaymentService
    {
        private readonly Func<string, IPaymentGateway> _gatewayFactory;
        private readonly IPedidoRepository _pedidos;
        private readonly BancoContext _db;
        private readonly IHubContext<PedidosHub> _hub;
        private readonly IPedidoAppService _pedidoAppService;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly IPaymentCredentialsResolver _creds;

        public PaymentService(
            Func<string, IPaymentGateway> gatewayFactory,
            IPedidoRepository pedidos,
            BancoContext db,
            IHubContext<PedidosHub> hub,
            IHttpContextAccessor httpContextAccessor,
            IPaymentCredentialsResolver creds,
            IPedidoAppService pedidoAppService)
        {
            _gatewayFactory = gatewayFactory;
            _pedidos = pedidos;
            _db = db;
            _hub = hub;
            _httpContextAccessor = httpContextAccessor;
            _creds = creds;
            _pedidoAppService = pedidoAppService;
        }

        // ===== Helpers de provedor =====
        private async Task<string> ResolvePixProviderAsync()
        {
            var user = _httpContextAccessor.HttpContext?.User;
            var pixManual = await _creds.GetAsync<WebApplicationPods.Payments.Options.PixManualOptions>(user!, "PixManual");
            if (pixManual != null && !string.IsNullOrWhiteSpace(pixManual.PixKey))
                return "PixManual";
            return "MercadoPago";
        }


        // ===== Cálculo do total (itens + frete − descontos) =====
        private static decimal TotalParaCobranca(PedidoModel p)
        {
            var subtotal = p.ValorTotal;

            // tenta encontrar campos comuns de frete/desconto por nome
            decimal frete = TryGetDecimalProp(p, "TaxaEntrega")
                          + TryGetDecimalProp(p, "ValorEntrega")
                          + TryGetDecimalProp(p, "Frete");

            decimal desconto = TryGetDecimalProp(p, "Desconto")
                             + TryGetDecimalProp(p, "ValorDesconto");

            var total = subtotal + frete - desconto;
            return total < 0 ? 0 : total;
        }

        private static decimal TryGetDecimalProp(object obj, string propName)
        {
            var pi = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (pi == null) return 0m;
            var raw = pi.GetValue(obj);
            if (raw == null) return 0m;
            try { return Convert.ToDecimal(raw, CultureInfo.InvariantCulture); }
            catch { return 0m; }
        }

        // ===== Fluxo principal =====
        public async Task<PaymentModel> StartPaymentAsync(
    PedidoModel pedido,
    PaymentMethod metodo)
        {
            ArgumentNullException.ThrowIfNull(pedido);

            // ==========================================
            // VALIDAR PEDIDO
            // ==========================================

            if (pedido.Id <= 0 ||
                pedido.LojaId <= 0 ||
                pedido.IsDeleted)
            {
                throw new InvalidOperationException(
                    "Pedido inválido para pagamento.");
            }

            // ==========================================
            // BLOQUEAR CARTÕES ONLINE
            // ==========================================

            if (metodo is PaymentMethod.CardCredit
                or PaymentMethod.CardDebit)
            {
                throw new NotSupportedException(
                    "O pagamento online por cartão " +
                    "está temporariamente indisponível.");
            }

            if (metodo is not
                (PaymentMethod.Cash or PaymentMethod.Pix))
            {
                throw new InvalidOperationException(
                    "Método de pagamento inválido.");
            }

            // ==========================================
            // CALCULAR VALOR
            // ==========================================

            var amount = Math.Round(
                TotalParaCobranca(pedido),
                2,
                MidpointRounding.AwayFromZero);

            if (amount <= 0)
            {
                throw new InvalidOperationException(
                    "O valor do pagamento deve ser maior que zero.");
            }

            // ==========================================
            // DEFINIR PROVEDOR
            // ==========================================

            var provider = metodo == PaymentMethod.Cash
                ? "None"
                : await ResolvePixProviderAsync();

            var gateway = provider == "None"
                ? null
                : _gatewayFactory(provider);

            // ==========================================
            // REGISTRAR PAGAMENTO
            // ==========================================

            var payment = new PaymentModel
            {
                PedidoId = pedido.Id,

                Metodo = metodo,

                Amount = amount,

                Provider = provider,

                Status = metodo == PaymentMethod.Cash
                    ? PaymentStatus.Pending
                    : PaymentStatus.Created,

                CardBrand = null,

                CardLast4 = null,

                ProviderPaymentId = string.Empty,

                ProviderOrderId = string.Empty
            };

            _db.Pagamentos.Add(payment);

            await _db.SaveChangesAsync();

            // ==========================================
            // INICIAR PIX
            // ==========================================

            if (metodo == PaymentMethod.Pix &&
                gateway != null)
            {
                var resultado =
                    await gateway.CreatePixAsync(
                        pedido,
                        amount);

                if (string.IsNullOrWhiteSpace(
                        resultado.ProviderPaymentId) ||
                    string.IsNullOrWhiteSpace(
                        resultado.QrData))
                {
                    throw new InvalidOperationException(
                        "O provedor não retornou um PIX válido.");
                }

                payment.ProviderPaymentId =
                    resultado.ProviderPaymentId;

                payment.PixQrData =
                    resultado.QrData;

                payment.PixQrBase64Png =
                    resultado.QrBase64Png;

                payment.Status =
                    PaymentStatus.Pending;
            }
            else if (metodo == PaymentMethod.Cash)
            {
                // ======================================
                // PAGAMENTO EM DINHEIRO
                // ======================================

                await _pedidoAppService.AtualizarStatusAsync(
                    pedido.Id,
                    "Aguardando Confirmação (Dinheiro)",
                    origem: "PaymentService.StartPayment");

                payment.Status =
                    PaymentStatus.Pending;
            }

            await _db.SaveChangesAsync();

            return payment;
        }


        public Task<bool> ConfirmCardAsync(int paymentId, string clientPayloadJson)
        {
            // Confirmação de cartão online desabilitada.
            //
            // Nenhum pagamento ou pedido deve ser alterado
            // enquanto a integração real estiver indisponível.

            return Task.FromResult(false);
        }

        public async Task ApplyWebhookAsync(HttpRequest request)
        {
            var mp = _gatewayFactory("MercadoPago");
            var parsed = await mp.HandleWebhookAsync(request);
            await ApplyWebhookParsedAsync(parsed);
        }

        private async Task ApplyWebhookParsedAsync((string providerPaymentId, PaymentStatus newStatus, decimal? paidAmount, string extra) parsed)
        {
            if (string.IsNullOrWhiteSpace(parsed.providerPaymentId)) return;

            var payment = await _db.Set<PaymentModel>()
                .FirstOrDefaultAsync(p => p.ProviderPaymentId == parsed.providerPaymentId);
            if (payment == null) return;

            if (payment.Status == PaymentStatus.Paid && parsed.newStatus != PaymentStatus.Paid)
                return;

            payment.Status = parsed.newStatus;
            if (parsed.newStatus == PaymentStatus.Paid)
                payment.PaidAt = DateTime.UtcNow;

            await _db.SaveChangesAsync();

            var statusTexto =
                parsed.newStatus == PaymentStatus.Paid ? "Pago" :
                parsed.newStatus == PaymentStatus.Failed ? "Pagamento Falhou" :
                parsed.newStatus == PaymentStatus.Canceled ? "Cancelado" :
                                                             "Pendente";

            await _pedidoAppService.AtualizarStatusAsync(
                     payment.PedidoId,
                     statusTexto,
                     origem: "PaymentService.Webhook");
        }
    }
}
