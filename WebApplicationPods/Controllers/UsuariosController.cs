using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;

namespace WebApplicationPods.Controllers
{
    [Authorize(Roles = "Admin")]
    public class UsuariosController : Controller
    {
        private readonly IUsuarioAppService _usuarioService;

        public UsuariosController(
            IUsuarioAppService usuarioService)
        {
            _usuarioService = usuarioService;
        }

        // ==========================================
        // TELA DE CADASTRO
        // ==========================================

        [HttpGet]
        public IActionResult Create()
        {
            return View(new UserCreateViewModel());
        }

        // ==========================================
        // CADASTRAR USUÁRIO
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            UserCreateViewModel vm)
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
                    vm.Role,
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
                        "Role" => nameof(vm.Role),

                        _ => string.Empty
                    };

                    ModelState.AddModelError(
                        campo,
                        erro.Description);
                }

                return View(vm);
            }

            TempData["Sucesso"] =
                "Usuário criado com sucesso.";

            return RedirectToAction(nameof(Create));
        }
    }
}
