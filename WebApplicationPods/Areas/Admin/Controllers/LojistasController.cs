using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;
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

            var lojistas =
                new List<ApplicationUser>();

            foreach (var usuario in usuarios)
            {
                var roles =
                    await _userManager.GetRolesAsync(usuario);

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
        // TELA DE CADASTRO
        // ==========================================

        [HttpGet]
        public IActionResult Create()
        {
            return View(
                new LojistaCreateViewModel());
        }

        // ==========================================
        // CADASTRAR LOJISTA
        // ==========================================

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
                AdicionarErros(resultado);

                return View(vm);
            }

            TempData["Sucesso"] =
                "Lojista criado com sucesso.";

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // TELA DE EDIÇÃO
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

        // ==========================================
        // EDITAR LOJISTA
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(
            LojistaEditViewModel vm)
        {
            if (!ModelState.IsValid)
            {
                return View(vm);
            }

            var resultado =
                await _usuarioService.EditarLojistaAsync(
                    User,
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
                "Lojista atualizado com sucesso.";

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // REDEFINIR SENHA DE LOJISTA
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetSenha(
            int id,
            string? novaSenha)
        {
            if (!ModelState.IsValid)
            {
                TempData["Erro"] =
                    "Não foi possível processar os dados " +
                    "da redefinição de senha.";

                return RedirectToAction(nameof(Index));
            }

            var resultado =
                await _usuarioService
                    .RedefinirSenhaLojistaAsync(
                        User,
                        id,
                        novaSenha,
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

                TempData["Erro"] =
                    string.Join(
                        "; ",
                        resultado.Errors.Select(
                            x => x.Description));

                return RedirectToAction(nameof(Index));
            }

            TempData["Sucesso"] =
                "Senha redefinida com sucesso. " +
                "As sessões anteriores do lojista " +
                "serão invalidadas.";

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

            if (roles.Count != 1 ||
                !roles.Contains("Lojista"))
            {
                return null;
            }

            return usuario;
        }

        // ==========================================
        // TRATAMENTO PADRONIZADO DE ERROS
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
    }
}
