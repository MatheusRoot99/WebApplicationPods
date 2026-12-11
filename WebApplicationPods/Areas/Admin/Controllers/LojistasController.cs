using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.Utils;
using WebApplicationPods.ViewModels;

namespace WebApplicationPods.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class LojistasController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IUsuarioAppService _usuarioService;

        public LojistasController(
            UserManager<ApplicationUser> userManager,
            IUsuarioAppService usuarioService)
        {
            _userManager = userManager;
            _usuarioService = usuarioService;
        }

        // ==========================================
        // LISTAR LOJISTAS
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var usuarios =
                await _userManager.GetUsersInRoleAsync(
                    "Lojista");

            var lojistas = new List<ApplicationUser>();

            foreach (var usuario in usuarios)
            {
                var roles =
                    await _userManager.GetRolesAsync(usuario);

                // Não apresentar contas com privilégios
                // adicionais neste gerenciamento.
                if (roles.Count == 1 &&
                    roles.Contains("Lojista"))
                {
                    lojistas.Add(usuario);
                }
            }

            return View(
                lojistas
                    .OrderBy(x => x.Nome)
                    .ToList());
        }

        // ==========================================
        // CADASTRAR LOJISTA
        // ==========================================

        [HttpGet]
        public IActionResult Create()
        {
            return View(new LojistaCreateViewModel());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            LojistaCreateViewModel vm)
        {
            if (!ModelState.IsValid)
            {
                return View(vm);
            }

            var resultado =
                await _usuarioService.CriarAsync(
                    vm.Nome,
                    vm.CPF,
                    vm.PhoneNumber,
                    vm.Email,
                    vm.Password,
                    "Lojista",
                    HttpContext.RequestAborted);

            if (!resultado.Succeeded)
            {
                foreach (var erro in resultado.Errors)
                {
                    var campo = erro.Code switch
                    {
                        "Nome" => nameof(vm.Nome),
                        "CPF" => nameof(vm.CPF),
                        "PhoneNumber" => nameof(vm.PhoneNumber),
                        "Email" => nameof(vm.Email),
                        "Password" => nameof(vm.Password),

                        _ => string.Empty
                    };

                    ModelState.AddModelError(
                        campo,
                        erro.Description);
                }

                return View(vm);
            }

            TempData["Sucesso"] =
                "Lojista criado com sucesso.";

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // EDITAR LOJISTA
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var usuario =
                await EncontrarLojistaAsync(id);

            if (usuario == null)
            {
                return NotFound();
            }

            var vm = new LojistaEditViewModel
            {
                Id = usuario.Id,
                Nome = usuario.Nome,
                CPF = usuario.CPF,
                PhoneNumber = usuario.PhoneNumber ?? "",
                Email = usuario.Email ?? ""
            };

            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(
            LojistaEditViewModel vm)
        {
            if (!ModelState.IsValid)
            {
                return View(vm);
            }

            var usuario =
                await EncontrarLojistaAsync(vm.Id);

            if (usuario == null)
            {
                return NotFound();
            }

            var cpf =
                vm.CPF.ApenasDigitos();

            var telefone =
                vm.PhoneNumber.ApenasDigitos();

            if ((telefone.Length is 12 or 13) &&
                telefone.StartsWith(
                    "55",
                    StringComparison.Ordinal))
            {
                telefone = telefone[2..];
            }

            // ==========================================
            // VALIDAR OS DADOS
            // ==========================================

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

            if (!ModelState.IsValid)
            {
                return View(vm);
            }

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
                         (x.PhoneNumber == telefone ||
                          x.CPF == telefone ||
                          x.PhoneNumber == "55" + telefone ||
                          x.PhoneNumber == "+55" + telefone));

            if (telefoneIndisponivel)
            {
                ModelState.AddModelError(
                    nameof(vm.PhoneNumber),
                    "Telefone indisponível ou já cadastrado.");
            }

            var novoEmail =
                string.IsNullOrWhiteSpace(vm.Email)
                    ? null
                    : vm.Email.Trim();

            if (novoEmail != null)
            {
                var emailNormalizado =
                    _userManager.NormalizeEmail(novoEmail);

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
            {
                return View(vm);
            }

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
                    novoEmail,
                    StringComparison.Ordinal);

            // ==========================================
            // ATUALIZAR USUÁRIO
            // ==========================================

            usuario.Nome = vm.Nome.Trim();

            usuario.CPF = cpf;

            // Mantém o UserName consistente com o CPF.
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
                usuario.Email = novoEmail;

                usuario.EmailConfirmed = false;
            }

            // Alterações de credenciais devem invalidar
            // as sessões anteriores.
            if (cpfAlterado ||
                telefoneAlterado ||
                emailAlterado)
            {
                usuario.SecurityStamp =
                    Guid.NewGuid().ToString();
            }

            var resultado =
                await _userManager.UpdateAsync(usuario);

            if (!resultado.Succeeded)
            {
                foreach (var erro in resultado.Errors)
                {
                    ModelState.AddModelError(
                        string.Empty,
                        erro.Description);
                }

                return View(vm);
            }

            TempData["Sucesso"] =
                "Lojista atualizado com sucesso.";

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // REDEFINIR SENHA
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetSenha(
            int id,
            string? novaSenha)
        {
            var usuario =
                await EncontrarLojistaAsync(id);

            if (usuario == null)
            {
                return NotFound();
            }

            var tamanhoMinimo =
                _userManager.Options.Password.RequiredLength;

            if (string.IsNullOrWhiteSpace(novaSenha) ||
                novaSenha.Length < tamanhoMinimo ||
                novaSenha.Length > 1024)
            {
                TempData["Erro"] =
                    $"A senha deve possuir pelo menos " +
                    $"{tamanhoMinimo} caracteres " +
                    "e no máximo 1024.";

                return RedirectToAction(nameof(Index));
            }

            var token =
                await _userManager
                    .GeneratePasswordResetTokenAsync(
                        usuario);

            var resultado =
                await _userManager.ResetPasswordAsync(
                    usuario,
                    token,
                    novaSenha);

            TempData[
                resultado.Succeeded
                    ? "Sucesso"
                    : "Erro"] =
                resultado.Succeeded
                    ? "Senha redefinida com sucesso."
                    : string.Join(
                        "; ",
                        resultado.Errors.Select(
                            x => x.Description));

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // EXCLUIR LOJISTA
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var usuario =
                await EncontrarLojistaAsync(id);

            if (usuario == null)
            {
                return NotFound();
            }

            // Evita excluir diretamente um usuário
            // que ainda esteja vinculado a uma loja.
            if (usuario.LojaId.HasValue)
            {
                TempData["Erro"] =
                    "Este lojista está vinculado a uma loja. " +
                    "Remova o vínculo antes de excluir a conta.";

                return RedirectToAction(nameof(Index));
            }

            try
            {
                var resultado =
                    await _userManager.DeleteAsync(usuario);

                TempData[
                    resultado.Succeeded
                        ? "Sucesso"
                        : "Erro"] =
                    resultado.Succeeded
                        ? "Lojista removido com sucesso."
                        : string.Join(
                            "; ",
                            resultado.Errors.Select(
                                x => x.Description));
            }
            catch (DbUpdateException)
            {
                TempData["Erro"] =
                    "Não foi possível excluir o lojista. " +
                    "Existem registros vinculados à conta.";
            }

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // LOCALIZAR EXCLUSIVAMENTE LOJISTAS
        // ==========================================

        private async Task<ApplicationUser?>
            EncontrarLojistaAsync(int id)
        {
            if (id <= 0)
            {
                return null;
            }

            var usuario =
                await _userManager.FindByIdAsync(
                    id.ToString());

            if (usuario == null)
            {
                return null;
            }

            var roles =
                await _userManager.GetRolesAsync(usuario);

            // Este controller não pode modificar
            // administradores, clientes ou entregadores.
            if (roles.Count != 1 ||
                !roles.Contains("Lojista"))
            {
                return null;
            }

            return usuario;
        }
    }
}
