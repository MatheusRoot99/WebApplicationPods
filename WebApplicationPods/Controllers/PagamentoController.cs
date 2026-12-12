using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WebApplicationPods.Data;
using WebApplicationPods.Enum;
using WebApplicationPods.Hubs;
using WebApplicationPods.Models;
using WebApplicationPods.Payments;
using WebApplicationPods.Payments.Gateways;
using WebApplicationPods.Services.Interface;

namespace WebApplicationPods.Controllers
{
    public class PagamentoController : Controller
    {
        private readonly IPaymentService _payments;
        private readonly BancoContext _db;
        private readonly IConfiguration _cfg;
        private readonly IWebHostEnvironment _env;

        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;

        private readonly IEstoqueService _estoque;
        private readonly IHubContext<PedidosHub> _hub;
        private readonly IPedidoAppService _pedidoAppService;

        private readonly ILogger<PagamentoController> _logger;

        public PagamentoController(
            IPaymentService payments,
            BancoContext db,
            IConfiguration cfg,
            IWebHostEnvironment env,
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            IEstoqueService estoque,
            IHubContext<PedidosHub> hub,
            IPedidoAppService pedidoAppService,
            ILogger<PagamentoController> logger)
        {
            _payments = payments;
            _db = db;
            _cfg = cfg;
            _env = env;

            _userManager = userManager;
            _signInManager = signInManager;

            _estoque = estoque;
            _hub = hub;
            _pedidoAppService = pedidoAppService;

            _logger = logger;
        }

        // ==========================================
        // CHECKOUT
        // ==========================================

        [HttpGet]
        [AllowAnonymous]
        [ResponseCache(
            NoStore = true,
            Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Checkout(
            int pedidoId,
            [FromServices] MercadoPagoGateway gateway)
        {
            if (pedidoId <= 0)
            {
                return NotFound();
            }

            var cancellationToken =
                HttpContext.RequestAborted;

            // ==========================================
            // LOCALIZAR PEDIDO
            // ==========================================

            var pedido = await _db.Pedidos
                .Include(p => p.Cliente)
                .Include(p => p.PedidoItens)
                    .ThenInclude(i => i.Produto)
                .AsSplitQuery()
                .FirstOrDefaultAsync(
                    p => p.Id == pedidoId &&
                         !p.IsDeleted,
                    cancellationToken);

            if (pedido == null ||
                !PodeAcessarPagamento(pedido))
            {
                return NotFound();
            }

            // ==========================================
            // VALIDAR MÉTODO DE PAGAMENTO
            // ==========================================

            var metodo =
                MapMetodo(pedido.MetodoPagamento);

            if (metodo != PaymentMethod.Pix)
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    "Método de pagamento online indisponível.");
            }

            // ==========================================
            // PERMITIR EXCLUSIVAMENTE TESTES
            // ==========================================

            if (!PixSandboxHabilitado())
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    "Pagamento online indisponível.");
            }

            // ==========================================
            // VALIDAR STATUS DO PEDIDO
            // ==========================================

            if (!StatusPermitePagamento(pedido.Status))
            {
                return Conflict(
                    "Este pedido não está disponível " +
                    "para pagamento.");
            }

            // ==========================================
            // VALIDAR LOJA
            // ==========================================

            var lojaAtiva = await _db.Lojas
                .AnyAsync(
                    l => l.Id == pedido.LojaId &&
                         l.Ativa,
                    cancellationToken);

            if (!lojaAtiva)
            {
                return Conflict(
                    "A loja está indisponível.");
            }

            // ==========================================
            // VALIDAR VALORES DO PEDIDO
            // ==========================================

            if (pedido.ValorTotal < 0 ||
                pedido.TaxaEntrega < 0 ||
                pedido.ValorTotal + pedido.TaxaEntrega <= 0 ||
                pedido.PedidoItens.Count == 0)
            {
                return Conflict(
                    "O pedido possui valores inválidos.");
            }

            // ==========================================
            // LOCALIZAR PAGAMENTO EXISTENTE
            // ==========================================

            var registros = await _db.Pagamentos
                .Where(p => p.PedidoId == pedido.Id)
                .Take(2)
                .ToListAsync(cancellationToken);

            if (registros.Count > 1)
            {
                _logger.LogWarning(
                    "Pedido possui múltiplos pagamentos. " +
                    "PedidoId: {PedidoId}, LojaId: {LojaId}",
                    pedido.Id,
                    pedido.LojaId);

                return Conflict(
                    "O pedido possui pagamentos que " +
                    "precisam de revisão.");
            }

            PaymentModel payment;

            try
            {
                // ==========================================
                // REUTILIZAR PAGAMENTO EXISTENTE
                // ==========================================

                if (registros.Count == 1)
                {
                    payment = registros[0];

                    if (payment.Metodo != PaymentMethod.Pix ||
                        !string.Equals(
                            payment.Provider,
                            "MercadoPago",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return Conflict(
                            "O pagamento registrado é incompatível.");
                    }

                    // Não criar outra cobrança caso exista
                    // uma tentativa anterior inconclusiva.

                    if (payment.Status != PaymentStatus.Pending ||
                        string.IsNullOrWhiteSpace(
                            payment.ProviderPaymentId))
                    {
                        return Conflict(
                            "O pagamento precisa ser reconciliado.");
                    }

                    var conferencia =
                        await gateway.ConferirPixAsync(
                            payment,
                            pedido,
                            cancellationToken);

                    if (!conferencia.DadosConferem)
                    {
                        _logger.LogWarning(
                            "Divergência financeira identificada. " +
                            "PedidoId: {PedidoId}, " +
                            "PagamentoId: {PagamentoId}",
                            pedido.Id,
                            payment.Id);

                        return Conflict(
                            "O pagamento não corresponde ao pedido.");
                    }

                    // Nesta etapa, nenhuma aprovação financeira
                    // será persistida automaticamente.

                    if (conferencia.Aprovado)
                    {
                        return Conflict(
                            "Pagamento identificado. " +
                            "Aguardando conferência administrativa.");
                    }

                    if (conferencia.StatusProvedor is not
                        ("pending" or "in_process"))
                    {
                        return Conflict(
                            "O pagamento não está mais disponível. " +
                            "Aguarde a conferência administrativa.");
                    }
                }
                else
                {
                    // ==========================================
                    // CRIAR PAGAMENTO
                    // ==========================================

                    payment =
    await _payments.StartPaymentAsync(
        pedido,
        PaymentMethod.Pix);
                }

                // ==========================================
                // CONFERIR PAGAMENTO LOCAL
                // ==========================================

                var valorEsperado =
                    MercadoPagoGateway.ObterValorEsperado(pedido);

                if (payment.PedidoId != pedido.Id ||
                    payment.Metodo != PaymentMethod.Pix ||
                    payment.Provider != "MercadoPago" ||
                    payment.Amount != valorEsperado ||
                    payment.Status != PaymentStatus.Pending ||
                    string.IsNullOrWhiteSpace(
                        payment.ProviderPaymentId) ||
                    string.IsNullOrWhiteSpace(
                        payment.PixQrData))
                {
                    return Conflict(
                        "Não foi possível validar a cobrança.");
                }
            }
            catch (Exception ex) when (
                ex is HttpRequestException ||
                ex is InvalidOperationException ||
                ex is JsonException ||
                ex is NotSupportedException ||
                ex is DbUpdateException)
            {
                _logger.LogWarning(
                    "Falha ao iniciar ou consultar pagamento. " +
                    "PedidoId: {PedidoId}, " +
                    "LojaId: {LojaId}, " +
                    "Tipo: {ExceptionType}",
                    pedido.Id,
                    pedido.LojaId,
                    ex.GetType().Name);

                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    "Não foi possível iniciar ou " +
                    "consultar o pagamento.");
            }

            // ==========================================
            // PREPARAR RESUMO DO PEDIDO
            // ==========================================

            // Utilizar os valores registrados no pedido.
            //
            // Não recalcular com os preços atuais
            // do catálogo de produtos.

            var itensResumo = pedido.PedidoItens
                .Select(i =>
                {
                    var precoAplicado =
                        i.PrecoUnitario;

                    var precoCheio =
                        i.PrecoOriginal ?? i.PrecoUnitario;

                    return new
                    {
                        Nome =
                            i.Produto?.Nome ??
                            $"Item #{i.ProdutoId}",

                        Qtd =
                            i.Quantidade,

                        Preco =
                            precoAplicado,

                        PrecoCheio =
                            precoCheio,

                        Subtotal =
                            precoAplicado * i.Quantidade,

                        SubtotalCheio =
                            precoCheio * i.Quantidade,

                        Img =
                            i.Produto?.ImagemUrl
                    };
                })
                .ToList();

            var subtotal =
                itensResumo.Sum(x => x.Subtotal);

            var subtotalCheio =
                itensResumo.Sum(x => x.SubtotalCheio);

            var desconto =
                Math.Max(0m, subtotalCheio - subtotal);

            var frete =
                pedido.TaxaEntrega;

            var total =
                payment.Amount;

            var totalItens = Math.Round(
                subtotal + frete,
                2,
                MidpointRounding.AwayFromZero);

            if (totalItens != total)
            {
                _logger.LogWarning(
                    "Divergência entre os itens e o valor cobrado. " +
                    "PedidoId: {PedidoId}",
                    pedido.Id);

                return Conflict(
                    "Os valores do pedido precisam de revisão.");
            }

            payment.Pedido = pedido;

            ViewBag.Itens = itensResumo;

            ViewBag.PedidoResumo = new
            {
                Numero = pedido.Id,

                Subtotal = subtotal,

                Frete = frete,

                Desconto = desconto,

                Total = total
            };

            // PIX não utiliza o Brick de cartões.
            // Não carregar credenciais de outro usuário.

            ViewBag.MP_PublicKey = string.Empty;

            return View(payment);
        }

        // ==========================================
        // CONSULTAR STATUS DO PAGAMENTO
        // ==========================================

        [HttpGet]
        [AllowAnonymous]
        [ResponseCache(
            NoStore = true,
            Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Status(int id)
        {
            if (id <= 0)
            {
                return NotFound();
            }

            var pagamento = await _db.Pagamentos
                .AsNoTracking()
                .Include(p => p.Pedido)
                .FirstOrDefaultAsync(
                    p => p.Id == id,
                    HttpContext.RequestAborted);

            if (pagamento?.Pedido == null ||
                !PodeAcessarPagamento(pagamento.Pedido))
            {
                return NotFound();
            }

            // ==========================================
            // IDENTIFICAR PAGAMENTOS ANTIGOS
            // ==========================================

            var pagamentoSimulado =
                string.Equals(
                    pagamento.ProviderPaymentId,
                    "mp_card_id_demo",
                    StringComparison.OrdinalIgnoreCase) ||

                string.Equals(
                    pagamento.ClientSecretOrToken,
                    "client_secret_demo",
                    StringComparison.OrdinalIgnoreCase);

            var status =
                pagamentoSimulado ||
                pagamento.Status == PaymentStatus.Paid

                    ? "RequiresReview"

                    : pagamento.Status.ToString();

            // ==========================================
            // EXPIRAÇÃO
            // ==========================================

            // Não inventar uma data de expiração.
            //
            // Não cancelar pagamentos localmente
            // com base no relógio do navegador.

            DateTime? expiresAtUtc = null;

            int? remainingSeconds = null;

            if (pagamento.ExpiresAt.HasValue)
            {
                expiresAtUtc = DateTime.SpecifyKind(
                    pagamento.ExpiresAt.Value,
                    DateTimeKind.Utc);

                remainingSeconds = (int)Math.Clamp(
                    (expiresAtUtc.Value - DateTime.UtcNow)
                        .TotalSeconds,
                    0d,
                    int.MaxValue);
            }

            // ==========================================
            // RETORNAR APENAS INFORMAÇÕES
            // ==========================================

            // Neste commit, a aprovação automática
            // permanece desabilitada.
            //
            // Este GET não altera:
            //
            // - Status do pagamento;
            // - Status do pedido;
            // - Estoque;
            // - Carrinho;
            // - Dados financeiros.

            return Json(new
            {
                paid = false,

                status,

                last4 = pagamento.CardLast4,

                brand = pagamento.CardBrand,

                paidAt = pagamento.PaidAt,

                pedidoId = pagamento.PedidoId,

                redirect = (string?)null,

                expiresAt =
                    expiresAtUtc?.ToString("o"),

                remainingSeconds
            });
        }

        // ==========================================
        // CONFERÊNCIA ADMINISTRATIVA DO PIX
        // ==========================================

        [HttpGet]
        [Authorize(Roles = "Admin")]
        [ResponseCache(
            NoStore = true,
            Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> ConferirPix(
            int id,
            [FromServices] MercadoPagoGateway gateway)
        {
            if (id <= 0)
            {
                return NotFound();
            }

            // Exige uma sessão administrativa válida,
            // com MFA e vínculo de administrador Master.

            var administrador =
                await ObterOperadorValidoAsync();

            if (administrador == null ||
                !await EhAdminMasterAsync(administrador))
            {
                return Forbid();
            }

            if (!PixSandboxHabilitado())
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    "Ambiente de teste indisponível.");
            }

            var pagamento = await _db.Pagamentos
                .AsNoTracking()
                .Include(p => p.Pedido)
                .FirstOrDefaultAsync(
                    p => p.Id == id,
                    HttpContext.RequestAborted);

            if (pagamento?.Pedido == null ||
                pagamento.Pedido.IsDeleted)
            {
                return NotFound();
            }

            if (pagamento.Metodo != PaymentMethod.Pix ||
                pagamento.Provider != "MercadoPago")
            {
                return Conflict(
                    "Este pagamento não utiliza PIX do Mercado Pago.");
            }

            try
            {
                var resultado =
                    await gateway.ConferirPixAsync(
                        pagamento,
                        pagamento.Pedido,
                        HttpContext.RequestAborted);

                _logger.LogInformation(
                    "Conferência administrativa de PIX. " +
                    "OperadorId: {OperadorId}, " +
                    "PagamentoId: {PagamentoId}, " +
                    "PedidoId: {PedidoId}, " +
                    "DadosConferem: {DadosConferem}, " +
                    "Aprovado: {Aprovado}",
                    administrador.Id,
                    pagamento.Id,
                    pagamento.PedidoId,
                    resultado.DadosConferem,
                    resultado.Aprovado);

                return Json(new
                {
                    pagamentoId =
                        pagamento.Id,

                    pedidoId =
                        pagamento.PedidoId,

                    lojaId =
                        pagamento.Pedido.LojaId,

                    valorEsperado =
                        pagamento.Amount,

                    dadosConferem =
                        resultado.DadosConferem,

                    aprovado =
                        resultado.Aprovado,

                    statusProvedor =
                        resultado.StatusProvedor,

                    mensagem =
                        resultado.Mensagem
                });
            }
            catch (Exception ex) when (
                ex is HttpRequestException ||
                ex is InvalidOperationException ||
                ex is JsonException ||
                ex is NotSupportedException)
            {
                _logger.LogWarning(
                    "Falha na conferência administrativa. " +
                    "PagamentoId: {PagamentoId}, " +
                    "Tipo: {ExceptionType}",
                    pagamento.Id,
                    ex.GetType().Name);

                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    "Não foi possível conferir o pagamento.");
            }
        }

        // ==========================================
        // CONFIRMAR CARTÃO
        // ==========================================

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public IActionResult ConfirmCard(int id)
        {
            // Cartões online temporariamente desabilitados.

            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new
                {
                    success = false,

                    message =
                        "O pagamento online por cartão " +
                        "está temporariamente indisponível."
                });
        }

        // ==========================================
        // WEBHOOK
        // ==========================================

        [HttpPost]
        [AllowAnonymous]
        public IActionResult Webhook()
        {
            // Será reimplementado no Commit 004C.
            //
            // Não aceitar notificações sem verificar:
            //
            // - Assinatura;
            // - Credencial da loja;
            // - Identidade do pagamento;
            // - Valor;
            // - Moeda;
            // - Referência externa;
            // - Idempotência.

            return StatusCode(
                StatusCodes.Status503ServiceUnavailable);
        }

        // ==========================================
        // CANCELAR PAGAMENTO ONLINE
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Cancelar(int id)
        {
            // Cancelar somente no banco não cancela
            // uma cobrança existente no Mercado Pago.
            //
            // A operação será revisada posteriormente.

            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new
                {
                    ok = false,

                    message =
                        "O cancelamento online está " +
                        "temporariamente indisponível."
                });
        }

        // ==========================================
        // APROVAR PAGAMENTO NA ENTREGA
        // ==========================================

        [HttpPost]
        [Authorize(Roles = "Admin,Lojista")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult>
            AprovarPagamentoEntrega(int pedidoId)
        {
            if (pedidoId <= 0)
            {
                return NotFound();
            }

            var cancellationToken =
                HttpContext.RequestAborted;

            // ==========================================
            // VALIDAR OPERADOR
            // ==========================================

            var operador =
                await ObterOperadorValidoAsync();

            if (operador == null)
            {
                return Forbid();
            }

            // ==========================================
            // LOCALIZAR PEDIDO
            // ==========================================

            var pedido = await _db.Pedidos
                .Include(p => p.Cliente)
                .FirstOrDefaultAsync(
                    p => p.Id == pedidoId &&
                         !p.IsDeleted,
                    cancellationToken);

            if (pedido == null)
            {
                return NotFound();
            }

            // ==========================================
            // VALIDAR ACESSO À LOJA
            // ==========================================

            if (!await PodeGerenciarPedidoAsync(
                    operador,
                    pedido))
            {
                return NotFound();
            }

            var lojaAtiva = await _db.Lojas
                .AnyAsync(
                    l => l.Id == pedido.LojaId &&
                         l.Ativa,
                    cancellationToken);

            if (!lojaAtiva)
            {
                return Conflict(
                    "A loja está indisponível.");
            }

            // ==========================================
            // VALIDAR MÉTODO DE PAGAMENTO
            // ==========================================

            var metodo =
                MapMetodo(pedido.MetodoPagamento);

            if (metodo is not
                (PaymentMethod.Cash or PaymentMethod.CardDebit))
            {
                return Conflict(
                    "Este pedido não utiliza pagamento na entrega.");
            }

            // ==========================================
            // VALIDAR STATUS DO PEDIDO
            // ==========================================

            var aguardandoPagamento =
                string.Equals(
                    pedido.Status,
                    "Aguardando Pagamento (Entrega)",
                    StringComparison.OrdinalIgnoreCase) ||

                string.Equals(
                    pedido.Status,
                    "Aguardando Confirmação (Dinheiro)",
                    StringComparison.OrdinalIgnoreCase);

            if (!aguardandoPagamento)
            {
                return Conflict(
                    "O pedido não está aguardando " +
                    "confirmação de pagamento na entrega.");
            }

            // ==========================================
            // IMPEDIR APROVAÇÃO DE COBRANÇAS ONLINE
            // ==========================================

            var possuiPagamentoOnline =
                await _db.Pagamentos.AnyAsync(
                    p => p.PedidoId == pedido.Id &&
                         (
                             p.Metodo == PaymentMethod.Pix ||

                             p.Metodo == PaymentMethod.CardCredit ||

                             p.Provider != "None"
                         ),
                    cancellationToken);

            if (possuiPagamentoOnline)
            {
                return Conflict(
                    "Este pedido possui um registro financeiro " +
                    "que precisa ser conferido.");
            }

            try
            {
                // ==========================================
                // CONFIRMAR PAGAMENTO
                // ==========================================

                var aprovado =
                    await _pedidoAppService.MarcarComoPagoAsync(
                        pedido.Id,

                        nomeResponsavel:
                            operador.Nome,

                        usuarioResponsavelId:
                            operador.Id.ToString(),

                        observacao:
                            "Pagamento na entrega confirmado.",

                        origem:
                            "PagamentoController.AprovarPagamentoEntrega");

                if (!aprovado)
                {
                    return Conflict(
                        "Não foi possível confirmar o pagamento.");
                }

                // ==========================================
                // BAIXAR ESTOQUE
                // ==========================================

                await EnsureBaixaEstoqueAsync(
                    pedido.Id);

                // ==========================================
                // NOTIFICAR LOJA
                // ==========================================

                await NotifyPaidAsync(pedido);

                _logger.LogInformation(
                    "Pagamento na entrega confirmado. " +
                    "OperadorId: {OperadorId}, " +
                    "PedidoId: {PedidoId}, " +
                    "LojaId: {LojaId}",
                    operador.Id,
                    pedido.Id,
                    pedido.LojaId);

                TempData["Sucesso"] =
                    "Pedido aprovado e estoque atualizado.";

                return RedirectToAction(
                    "Index",
                    "PedidosAdmin",
                    new { id = pedido.Id });
            }
            catch (Exception ex) when (
                ex is DbUpdateException ||
                ex is InvalidOperationException)
            {
                _logger.LogError(
                    "Falha durante a aprovação na entrega. " +
                    "PedidoId: {PedidoId}, " +
                    "LojaId: {LojaId}, " +
                    "Tipo: {ExceptionType}",
                    pedido.Id,
                    pedido.LojaId,
                    ex.GetType().Name);

                return Conflict(
                    "Não foi possível concluir a operação. " +
                    "Confira o pagamento e o estoque antes " +
                    "de realizar uma nova tentativa.");
            }
        }

        // ==========================================
        // CONFIRMAR PIX MANUAL
        // ==========================================

        [HttpPost]
        [Authorize(Roles = "Admin,Lojista")]
        [ValidateAntiForgeryToken]
        public IActionResult ConfirmarPixManual(
            int pagamentoId)
        {
            // O PIX online deverá ser confirmado
            // exclusivamente através do provedor.

            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                "PIX manual indisponível.");
        }

        // ==========================================
        // VALIDAR TITULARIDADE DO PAGAMENTO
        // ==========================================

        private bool PodeAcessarPagamento(
            PedidoModel pedido)
        {
            if (pedido.IsDeleted ||
                pedido.LojaId <= 0 ||
                string.IsNullOrWhiteSpace(
                    pedido.RastreioToken))
            {
                return false;
            }

            var token =
                Request.Cookies["last_order_token"];

            if (string.IsNullOrWhiteSpace(token) ||
                token.Length > 64)
            {
                return false;
            }

            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(token),
                Encoding.UTF8.GetBytes(
                    pedido.RastreioToken));
        }

        // ==========================================
        // VALIDAR OPERADOR AUTENTICADO
        // ==========================================

        private async Task<ApplicationUser?>
            ObterOperadorValidoAsync()
        {
            if (User.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var usuario =
                await _signInManager
                    .ValidateSecurityStampAsync(User);

            if (usuario == null)
            {
                return null;
            }

            if (await _userManager.IsLockedOutAsync(usuario))
            {
                return null;
            }

            if (!await _signInManager.CanSignInAsync(usuario))
            {
                return null;
            }

            return usuario;
        }

        // ==========================================
        // VALIDAR ADMINISTRADOR MASTER
        // ==========================================

        private async Task<bool> EhAdminMasterAsync(
            ApplicationUser usuario)
        {
            if (usuario.LojaId.HasValue)
            {
                return false;
            }

            if (!User.IsInRole("Admin"))
            {
                return false;
            }

            if (!User.HasClaim("amr", "mfa"))
            {
                return false;
            }

            if (!await _userManager
                    .GetTwoFactorEnabledAsync(usuario))
            {
                return false;
            }

            return await _userManager.IsInRoleAsync(
                usuario,
                "Admin");
        }

        // ==========================================
        // VALIDAR AUTORIZAÇÃO SOBRE PEDIDO
        // ==========================================

        private async Task<bool> PodeGerenciarPedidoAsync(
            ApplicationUser operador,
            PedidoModel pedido)
        {
            if (pedido.IsDeleted ||
                pedido.LojaId <= 0)
            {
                return false;
            }

            if (User.IsInRole("Admin"))
            {
                return await EhAdminMasterAsync(
                    operador);
            }

            if (!User.IsInRole("Lojista"))
            {
                return false;
            }

            if (!await _userManager.IsInRoleAsync(
                    operador,
                    "Lojista"))
            {
                return false;
            }

            // Nunca utilizar somente a loja da sessão.
            //
            // O vínculo persistido no banco
            // determina a autorização.

            return operador.LojaId == pedido.LojaId;
        }

        // ==========================================
        // BAIXAR ESTOQUE
        // ==========================================

        private async Task EnsureBaixaEstoqueAsync(
            int pedidoId)
        {
            var existeNaoBaixado =
                await _db.Set<PedidoItemModel>()
                    .AnyAsync(
                        i => i.PedidoId == pedidoId &&
                             !i.EstoqueBaixado);

            if (existeNaoBaixado)
            {
                await _estoque
                    .BaixarEstoquePedidoAsync(pedidoId);
            }
        }

        // ==========================================
        // NOTIFICAR PAGAMENTO
        // ==========================================

        private Task NotifyPaidAsync(
            PedidoModel pedido)
        {
            if (pedido.LojaId <= 0)
            {
                return Task.CompletedTask;
            }

            // Não enviar notificações financeiras
            // ao grupo global de lojistas.

            var group =
                PedidosHub.LojaGroup(pedido.LojaId);

            return _hub.Clients.Group(group)
                .SendAsync("NewOrder", new
                {
                    id = pedido.Id,

                    cliente =
                        pedido.Cliente?.Nome ??
                        $"Cliente #{pedido.ClienteId}",

                    valor =
                        pedido.ValorTotal +
                        pedido.TaxaEntrega,

                    quando =
                        pedido.DataPedido.ToString("o"),

                    metodo =
                        pedido.MetodoPagamento,

                    status =
                        "Pago",

                    retirada =
                        pedido.RetiradaNoLocal
                });
        }

        // ==========================================
        // VERIFICAR AMBIENTE DE TESTES
        // ==========================================

        private bool PixSandboxHabilitado()
        {
            return _env.IsDevelopment() &&
                   _cfg.GetValue<bool>(
                       "Payments:EnablePixSandbox");
        }

        // ==========================================
        // VALIDAR STATUS PARA PAGAMENTO ONLINE
        // ==========================================

        private static bool StatusPermitePagamento(
            string? status)
        {
            return string.Equals(
                       status,
                       "Pendente",
                       StringComparison.OrdinalIgnoreCase) ||

                   string.Equals(
                       status,
                       "Aguardando Pagamento",
                       StringComparison.OrdinalIgnoreCase);
        }

        // ==========================================
        // MAPEAR MÉTODO DE PAGAMENTO
        // ==========================================

        private static PaymentMethod? MapMetodo(
            string? metodo)
        {
            if (string.IsNullOrWhiteSpace(metodo))
            {
                return null;
            }

            return metodo.Trim().ToLowerInvariant() switch
            {
                "dinheiro" =>
                    PaymentMethod.Cash,

                "pix" =>
                    PaymentMethod.Pix,

                "cartão de crédito" or
                "cartao de credito" =>
                    PaymentMethod.CardCredit,

                "cartão de débito" or
                "cartao de debito" or
                "débito na entrega" or
                "debito na entrega" =>
                    PaymentMethod.CardDebit,

                _ => null
            };
        }
    }
}
