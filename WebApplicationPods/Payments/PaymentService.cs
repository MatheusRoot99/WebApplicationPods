using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Reflection;
using WebApplicationPods.Data;
using WebApplicationPods.Enum;
using WebApplicationPods.Hubs;
using WebApplicationPods.Models;
using WebApplicationPods.Repository.Interface;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.Payments.Gateways;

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
        private static decimal TotalParaCobranca(PedidoModel pedido)
        {
            return MercadoPagoGateway.ObterValorEsperado(pedido);
        }


        // ===== Fluxo principal =====
        public async Task<PaymentModel> StartPaymentAsync(
    PedidoModel pedido,
    PaymentMethod metodo)
        {
            ArgumentNullException.ThrowIfNull(pedido);

            if (pedido.Id <= 0 ||
                pedido.LojaId <= 0 ||
                pedido.IsDeleted)
            {
                throw new InvalidOperationException(
                    "Pedido inválido para pagamento.");
            }

            if (metodo is not
                (PaymentMethod.Pix or PaymentMethod.Cash))
            {
                throw new NotSupportedException(
                    "Método de pagamento online indisponível.");
            }

            var amount = TotalParaCobranca(pedido);

            if (amount <= 0)
            {
                throw new InvalidOperationException(
                    "Valor de pagamento inválido.");
            }

            var provider = metodo == PaymentMethod.Pix
                ? "MercadoPago"
                : "None";

            var existente = await _db.Pagamentos
                .AsNoTracking()
                .AnyAsync(p => p.PedidoId == pedido.Id);

            if (existente)
            {
                throw new InvalidOperationException(
                    "O pedido já possui um registro de pagamento.");
            }

            var payment = new PaymentModel
            {
                PedidoId = pedido.Id,

                Metodo = metodo,

                Amount = amount,

                Provider = provider,

                Status = metodo == PaymentMethod.Cash
                    ? PaymentStatus.Pending
                    : PaymentStatus.Created,

                ProviderPaymentId = string.Empty,

                ProviderOrderId = string.Empty,

                CreatedAt = DateTime.UtcNow
            };

            _db.Pagamentos.Add(payment);

            await _db.SaveChangesAsync();

            if (metodo == PaymentMethod.Pix)
            {
                var gateway = _gatewayFactory("MercadoPago");

                var resultado = await gateway.CreatePixAsync(
                    pedido,
                    amount);

                payment.ProviderPaymentId =
                    resultado.ProviderPaymentId;

                payment.PixQrData =
                    resultado.QrData;

                payment.PixQrBase64Png =
                    resultado.QrBase64Png;

                payment.Status =
                    PaymentStatus.Pending;
            }
            else
            {
                await _pedidoAppService.AtualizarStatusAsync(
                    pedido.Id,
                    "Aguardando Confirmação (Dinheiro)",
                    origem: "PaymentService.StartPayment");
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

        public Task ApplyWebhookAsync(HttpRequest request)
        {
            return Task.FromException(
                new NotSupportedException(
                    "Webhook aguardando validação de assinatura " +
                    "e processamento transacional."));
        }
    }
}
