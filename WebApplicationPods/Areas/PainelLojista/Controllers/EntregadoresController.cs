using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Data;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.Utils;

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
                return Forbid();

            var entregador =
                await EncontrarEntregadorSeguroAsync(
                    vm.Id,
                    lojaId.Value);

            if (entregador?.Usuario == null)
                return NotFound();

            // Não confiar no UserId enviado pelo formulário.
            var usuario = entregador.Usuario;

            if (!ModelState.IsValid)
                return View(vm);

            var nome =
                (vm.Nome ?? string.Empty).Trim();

            var cpf =
                ApenasDigitos(vm.CPF);

            var telefone =
                NormalizarTelefone(vm.PhoneNumber);

            var email =
                string.IsNullOrWhiteSpace(vm.Email)
                    ? null
                    : vm.Email.Trim();

            // ==========================================
            // VALIDAR DADOS
            // ==========================================

            if (string.IsNullOrWhiteSpace(nome) ||
                nome.Length > 150)
            {
                ModelState.AddModelError(
                    nameof(vm.Nome),
                    "Informe um nome válido.");
            }

            if (!CpfValidator.EhCpfValido(cpf))
            {
                ModelState.AddModelError(
                    nameof(vm.CPF),
                    "CPF inválido.");
            }

            if (telefone.Length is not (10 or 11))
            {
                ModelState.AddModelError(
                    nameof(vm.PhoneNumber),
                    "Informe um telefone válido com DDD.");
            }

            if (email != null && email.Length > 254)
            {
                ModelState.AddModelError(
                    nameof(vm.Email),
                    "E-mail inválido.");
            }

            if (!ModelState.IsValid)
                return View(vm);

            // ==========================================
            // VERIFICAR DUPLICIDADES
            // ==========================================

            var cpfIndisponivel =
                await _userManager.Users.AnyAsync(
                    x => x.Id != usuario.Id &&
                         (x.CPF == cpf ||
                          x.PhoneNumber == cpf ||
                          x.PhoneNumber == "55" + cpf ||
                          x.PhoneNumber == "+55" + cpf));

            if (cpfIndisponivel)
            {
                ModelState.AddModelError(
                    nameof(vm.CPF),
                    "CPF indisponível ou já cadastrado.");
            }

            var telefoneIndisponivel =
                await _userManager.Users.AnyAsync(
                    x => x.Id != usuario.Id &&
                         (x.CPF == telefone ||
                          x.PhoneNumber == telefone ||
                          x.PhoneNumber == "55" + telefone ||
                          x.PhoneNumber == "+55" + telefone));

            if (telefoneIndisponivel)
            {
                ModelState.AddModelError(
                    nameof(vm.PhoneNumber),
                    "Telefone indisponível ou já cadastrado.");
            }

            if (email != null)
            {
                var emailNormalizado =
                    _userManager.NormalizeEmail(email);

                var emailIndisponivel =
                    await _userManager.Users.AnyAsync(
                        x => x.Id != usuario.Id &&
                             x.NormalizedEmail ==
                                 emailNormalizado);

                if (emailIndisponivel)
                {
                    ModelState.AddModelError(
                        nameof(vm.Email),
                        "E-mail já cadastrado.");
                }
            }

            if (!ModelState.IsValid)
                return View(vm);

            // ==========================================
            // IDENTIFICAR ALTERAÇÕES SENSÍVEIS
            // ==========================================

            var cpfAlterado =
                !string.Equals(
                    usuario.CPF,
                    cpf,
                    StringComparison.Ordinal);

            var telefoneAlterado =
                !string.Equals(
                    usuario.PhoneNumber,
                    telefone,
                    StringComparison.Ordinal);

            var emailAlterado =
                !string.Equals(
                    usuario.Email,
                    email,
                    StringComparison.Ordinal);

            var statusAlterado =
                entregador.Ativo != vm.Ativo;

            await using var transaction =
                await _context.Database
                    .BeginTransactionAsync();

            try
            {
                // ==========================================
                // ATUALIZAR USUÁRIO
                // ==========================================

                usuario.Nome = nome;

                usuario.CPF = cpf;

                if (cpfAlterado)
                {
                    usuario.UserName = cpf;
                }

                usuario.PhoneNumber = telefone;

                if (telefoneAlterado)
                {
                    usuario.PhoneNumberConfirmed = false;
                }

                if (emailAlterado)
                {
                    usuario.Email = email;

                    usuario.EmailConfirmed = false;
                }

                // Invalidar sessões anteriores quando
                // houver alterações sensíveis.
                if (cpfAlterado ||
                    telefoneAlterado ||
                    emailAlterado ||
                    statusAlterado)
                {
                    usuario.SecurityStamp =
                        Guid.NewGuid().ToString();
                }

                // Não permitir alteração de LojaId,
                // UserId ou perfil por este formulário.

                // ==========================================
                // ATUALIZAR REGISTRO DO ENTREGADOR
                // ==========================================

                entregador.Nome = nome;

                entregador.Telefone = telefone;

                entregador.Veiculo =
                    vm.Veiculo?.Trim();

                entregador.PlacaVeiculo =
                    vm.PlacaVeiculo?.Trim();

                entregador.Observacoes =
                    vm.Observacoes?.Trim();

                entregador.Ativo = vm.Ativo;

                var resultado =
                    await _userManager.UpdateAsync(usuario);

                if (!resultado.Succeeded)
                {
                    AdicionarErros(resultado);

                    return View(vm);
                }

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                TempData["Sucesso"] =
                    "Entregador atualizado com sucesso.";

                return RedirectToAction(nameof(Index));
            }
            catch (DbUpdateException)
            {
                ModelState.AddModelError(
                    string.Empty,
                    "Não foi possível atualizar o entregador. " +
                    "Verifique os dados e tente novamente.");

                return View(vm);
            }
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
                return Forbid();

            var entregador =
                await EncontrarEntregadorSeguroAsync(
                    id,
                    lojaId.Value);

            if (entregador?.Usuario == null)
                return NotFound();

            await using var transaction =
                await _context.Database
                    .BeginTransactionAsync();

            try
            {
                entregador.Ativo = !entregador.Ativo;

                var resultado =
                    await _userManager
                        .UpdateSecurityStampAsync(
                            entregador.Usuario);

                if (!resultado.Succeeded)
                {
                    TempData["Erro"] =
                        "Não foi possível alterar o status.";

                    return RedirectToAction(nameof(Index));
                }

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                TempData["Sucesso"] = entregador.Ativo
                    ? "Entregador ativado com sucesso."
                    : "Entregador inativado com sucesso.";
            }
            catch (DbUpdateException)
            {
                TempData["Erro"] =
                    "Não foi possível alterar o status.";
            }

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
                return Forbid();

            await using var transaction =
                await _context.Database
                    .BeginTransactionAsync(
                        IsolationLevel.Serializable);

            try
            {
                var entregador =
                    await EncontrarEntregadorSeguroAsync(
                        id,
                        lojaId.Value);

                if (entregador?.Usuario == null)
                    return NotFound();

                var usuario = entregador.Usuario;

                // Preservar pedidos e históricos de entrega.
                // Ignora filtros apenas para a verificação
                // de integridade antes da exclusão.

                var possuiPedidos =
                    await _context.Pedidos
                        .IgnoreQueryFilters()
                        .AnyAsync(
                            x => x.EntregadorId ==
                                 entregador.Id);

                var possuiEntregas =
                    await _context.Entregas
                        .IgnoreQueryFilters()
                        .AnyAsync(
                            x => x.EntregadorId ==
                                 entregador.Id);

                if (possuiPedidos || possuiEntregas)
                {
                    TempData["Erro"] =
                        "Este entregador possui histórico " +
                        "de pedidos ou entregas. " +
                        "Utilize a opção Inativar.";

                    return RedirectToAction(nameof(Index));
                }

                // Protege vínculos inconsistentes
                // com contas responsáveis por lojas.

                var possuiVinculoLoja =
                    await _context.Lojas.AnyAsync(
                        x => x.DonoUserId == usuario.Id);

                var possuiVinculoConfig =
                    await _context.LojaConfigs
                        .IgnoreQueryFilters()
                        .AnyAsync(
                            x => x.LojistaUserId == usuario.Id);

                if (possuiVinculoLoja ||
                    possuiVinculoConfig)
                {
                    TempData["Erro"] =
                        "A conta possui vínculos adicionais " +
                        "e não pode ser excluída.";

                    return RedirectToAction(nameof(Index));
                }

                // Remove o registro operacional.
                _context.Entregadores.Remove(entregador);

                await _context.SaveChangesAsync();

                // Remove a conta do Identity.
                var resultado =
                    await _userManager.DeleteAsync(usuario);

                if (!resultado.Succeeded)
                {
                    TempData["Erro"] =
                        "Não foi possível excluir a conta.";

                    return RedirectToAction(nameof(Index));
                }

                await transaction.CommitAsync();

                TempData["Sucesso"] =
                    "Entregador removido com sucesso.";
            }
            catch (DbUpdateException)
            {
                TempData["Erro"] =
                    "Não foi possível excluir o entregador. " +
                    "Existem registros vinculados à conta.";
            }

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

        private static string ApenasDigitos(
            string? valor)
        {
            return new string(
                (valor ?? string.Empty)
                    .Where(c => c >= '0' && c <= '9')
                    .ToArray());
        }

        private static string NormalizarTelefone(
            string? telefone)
        {
            var digitos = ApenasDigitos(telefone);

            if ((digitos.Length is 12 or 13) &&
                digitos.StartsWith(
                    "55",
                    StringComparison.Ordinal))
            {
                digitos = digitos[2..];
            }

            return digitos;
        }
    }
}
