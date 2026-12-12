using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;

namespace WebApplicationPods.Areas.PainelLojista.Controllers
{
    [Area("PainelLojista")]
    [Authorize(Roles = "Lojista,Admin")]
    public class EntregadoresController : Controller
    {
        private readonly BancoContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly ICurrentLojaService _currentLoja;
        private readonly IUsuarioAppService _usuarioService;

        public EntregadoresController(
            BancoContext context,
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            ICurrentLojaService currentLoja,
            IUsuarioAppService usuarioService)
        {
            _context = context;
            _userManager = userManager;
            _signInManager = signInManager;
            _currentLoja = currentLoja;
            _usuarioService = usuarioService;
        }

        // ==========================================
        // IDENTIFICAR A LOJA AUTORIZADA
        // ==========================================

        private async Task<int?> ObterLojaAutorizadaAsync()
        {
            var user = await _signInManager
                .ValidateSecurityStampAsync(User);

            if (user == null)
                return null;

            if (await _userManager.IsLockedOutAsync(user))
                return null;

            if (!await _signInManager.CanSignInAsync(user))
                return null;

            int? lojaId;

            // Administrador Master pode gerenciar
            // a loja selecionada na sessão.
            if (User.IsInRole("Admin") &&
                await _userManager.IsInRoleAsync(user, "Admin"))
            {
                if (user.LojaId.HasValue)
                    return null;

                lojaId = _currentLoja.LojaId;
            }
            else if (
                User.IsInRole("Lojista") &&
                await _userManager.IsInRoleAsync(
                    user, "Lojista"))
            {
                // A loja do lojista vem exclusivamente
                // do vínculo persistido no banco.
                lojaId = user.LojaId;
            }
            else
            {
                return null;
            }

            if (!lojaId.HasValue || lojaId.Value <= 0)
                return null;

            var lojaValida =
                await _context.Lojas.AnyAsync(
                    x => x.Id == lojaId.Value &&
                         x.Ativa,
                    HttpContext.RequestAborted);

            return lojaValida ? lojaId : null;
        }

        // ==========================================
        // CONSULTA RESTRITA À LOJA AUTORIZADA
        // ==========================================

        private IQueryable<EntregadorModel>
            ConsultarEntregadores(int lojaId)
        {
            // O BancoContext captura a loja da sessão
            // durante sua criação.
            // Aqui utilizamos o vínculo já autorizado,
            // com um filtro explícito e obrigatório.
            return _context.Entregadores
                .IgnoreQueryFilters()
                .Where(x => x.LojaId == lojaId);
        }

        // ==========================================
        // LISTAR ENTREGADORES
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var lojaId =
                await ObterLojaAutorizadaAsync();

            if (!lojaId.HasValue)
                return Forbid();

            var entregadores =
                await ConsultarEntregadores(lojaId.Value)
                    .AsNoTracking()
                    .OrderByDescending(x => x.Ativo)
                    .ThenBy(x => x.Nome)
                    .ToListAsync(
                        HttpContext.RequestAborted);

            return View(entregadores);
        }

        // ==========================================
        // TELA DE CADASTRO
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var lojaId =
                await ObterLojaAutorizadaAsync();

            if (!lojaId.HasValue)
                return Forbid();

            return View(
                new EntregadorCreateViewModel());
        }

        // ==========================================
        // CADASTRAR ENTREGADOR
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            EntregadorCreateViewModel vm)
        {
            var lojaId =
                await ObterLojaAutorizadaAsync();

            if (!lojaId.HasValue)
                return Forbid();

            if (!ModelState.IsValid)
                return View(vm);

            var resultado =
                await _usuarioService
                    .CriarEntregadorAsync(
                        lojaId.Value,
                        vm,
                        HttpContext.RequestAborted);

            if (!resultado.Succeeded)
            {
                AdicionarErros(resultado);

                return View(vm);
            }

            TempData["Sucesso"] =
                "Entregador cadastrado com sucesso.";

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // TELA DE EDIÇÃO
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var lojaId =
                await ObterLojaAutorizadaAsync();

            if (!lojaId.HasValue)
                return Forbid();

            var entregador =
                await EncontrarEntregadorSeguroAsync(
                    id, lojaId.Value);

            if (entregador?.Usuario == null)
                return NotFound();

            var vm = new EntregadorEditViewModel
            {
                Id = entregador.Id,
                UserId = entregador.UserId,
                Nome = entregador.Nome,

                CPF = entregador.Usuario.CPF,

                PhoneNumber =
                    entregador.Usuario.PhoneNumber
                    ?? entregador.Telefone,

                Email = entregador.Usuario.Email,

                Veiculo = entregador.Veiculo,
                PlacaVeiculo = entregador.PlacaVeiculo,
                Observacoes = entregador.Observacoes,
                Ativo = entregador.Ativo
            };

            return View(vm);
        }

        // ==========================================
        // ATUALIZAR ENTREGADOR
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(
    EntregadorEditViewModel vm)
        {
            var lojaId =
                await ObterLojaAutorizadaAsync();

            if (!lojaId.HasValue)
            {
                return Forbid();
            }

            if (!ModelState.IsValid)
            {
                return View(vm);
            }

            var resultado =
                await _usuarioService.EditarEntregadorAsync(
                    User,
                    lojaId.Value,
                    vm,
                    HttpContext.RequestAborted);

            if (!resultado.Succeeded)
            {
                if (resultado.Errors.Any(
                        x => x.Code == "AcessoNegado"))
                {
                    return Forbid();
                }

                if (resultado.Errors.Any(
                        x => x.Code == "NaoEncontrado"))
                {
                    return NotFound();
                }

                AdicionarErros(resultado);

                return View(vm);
            }

            TempData["Sucesso"] =
                "Entregador atualizado com sucesso.";

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // ATIVAR OU INATIVAR ENTREGADOR
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleAtivo(int id)
        {
            var lojaId =
                await ObterLojaAutorizadaAsync();

            if (!lojaId.HasValue)
            {
                return Forbid();
            }

            var resultado =
                await _usuarioService
                    .AlternarAtivoEntregadorAsync(
                        User,
                        lojaId.Value,
                        id,
                        HttpContext.RequestAborted);

            if (!resultado.Succeeded)
            {
                if (resultado.Errors.Any(
                        e => e.Code == "AcessoNegado"))
                {
                    return Forbid();
                }

                if (resultado.Errors.Any(
                        e => e.Code == "NaoEncontrado"))
                {
                    return NotFound();
                }

                TempData["Erro"] =
                    string.Join(
                        "; ",
                        resultado.Errors.Select(
                            e => e.Description));

                return RedirectToAction(nameof(Index));
            }

            TempData["Sucesso"] =
                "Status do entregador atualizado.";

            return RedirectToAction(nameof(Index));
        }


        // ==========================================
        // EXCLUIR ENTREGADOR
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var lojaId =
                await ObterLojaAutorizadaAsync();

            if (!lojaId.HasValue)
            {
                return Forbid();
            }

            var resultado =
                await _usuarioService.ExcluirEntregadorAsync(
                    User,
                    lojaId.Value,
                    id,
                    HttpContext.RequestAborted);

            if (!resultado.Succeeded)
            {
                if (resultado.Errors.Any(
                        e => e.Code == "AcessoNegado"))
                {
                    return Forbid();
                }

                if (resultado.Errors.Any(
                        e => e.Code == "NaoEncontrado"))
                {
                    return NotFound();
                }

                TempData["Erro"] =
                    string.Join(
                        "; ",
                        resultado.Errors.Select(
                            e => e.Description));

                return RedirectToAction(nameof(Index));
            }

            TempData["Sucesso"] =
                "Entregador removido com sucesso.";

            return RedirectToAction(nameof(Index));
        }


        // ==========================================
        // LOCALIZAR ENTREGADOR COM SEGURANÇA
        // ==========================================

        private async Task<EntregadorModel?>
            EncontrarEntregadorSeguroAsync(
                int id,
                int lojaId)
        {
            if (id <= 0 || lojaId <= 0)
                return null;

            var entregador =
                await ConsultarEntregadores(lojaId)
                    .Include(x => x.Usuario)
                    .FirstOrDefaultAsync(
                        x => x.Id == id);

            if (entregador?.Usuario == null)
                return null;

            // O vínculo deve corresponder nos dois registros.
            if (entregador.Usuario.LojaId != lojaId ||
                entregador.UserId != entregador.Usuario.Id)
            {
                return null;
            }

            var roles =
                await _userManager.GetRolesAsync(
                    entregador.Usuario);

            // Somente contas exclusivamente de entregador
            // podem ser alteradas por este controller.
            if (roles.Count != 1 ||
                !roles.Contains("Entregador"))
            {
                return null;
            }

            return entregador;
        }

        // ==========================================
        // TRATAMENTO DOS ERROS DO IDENTITY
        // ==========================================

        private void AdicionarErros(
    IdentityResult resultado)
        {
            foreach (var erro in resultado.Errors)
            {
                var campo = erro.Code switch
                {
                    "Nome" => "Nome",
                    "CPF" => "CPF",
                    "PhoneNumber" => "PhoneNumber",
                    "Email" => "Email",
                    "Password" => "Password",
                    "Veiculo" => "Veiculo",
                    "PlacaVeiculo" => "PlacaVeiculo",
                    "Observacoes" => "Observacoes",
                    _ => string.Empty
                };

                ModelState.AddModelError(
                    campo,
                    erro.Description);
            }
        }

        // ==========================================
        // NORMALIZAÇÃO
        // ==========================================
    }
}
