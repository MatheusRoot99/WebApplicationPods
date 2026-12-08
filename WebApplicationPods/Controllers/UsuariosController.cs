using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Utils;

namespace WebApplicationPods.Controllers
{
    [Authorize(Roles = "Admin")]
    public class UsuariosController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly RoleManager<IdentityRole<int>> _roleManager;
        private readonly BancoContext _db;
        private readonly ILogger<UsuariosController> _logger;

        public UsuariosController(
            UserManager<ApplicationUser> userManager,
            RoleManager<IdentityRole<int>> roleManager,
            BancoContext db,
            ILogger<UsuariosController> logger)
        {
            _userManager = userManager;
            _roleManager = roleManager;
            _db = db;
            _logger = logger;
        }

        [HttpGet]
        public IActionResult Create() => View(new UserCreateViewModel());

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(UserCreateViewModel vm)
        {
            if (!ModelState.IsValid)
                return View(vm);

            // Lista fechada definida no servidor; nunca criar perfis a partir do formulário.
            var role = UserCreateViewModel.AllowedRoles.FirstOrDefault(
                value => value.Equals(vm.Role, StringComparison.Ordinal));
            if (role == null || !await _roleManager.RoleExistsAsync(role))
            {
                ModelState.AddModelError(nameof(vm.Role), "Selecione um perfil válido.");
                return View(vm);
            }

            var cpf = vm.CPF.ApenasDigitos();
            var phone = vm.PhoneNumber.ApenasDigitos();
            if ((phone.Length is 12 or 13) && phone.StartsWith("55", StringComparison.Ordinal))
                phone = phone[2..];

            if (!CpfValidator.EhCpfValido(cpf))
            {
                ModelState.AddModelError(nameof(vm.CPF), "CPF inválido.");
                return View(vm);
            }

            if (phone.Length is not (10 or 11))
            {
                ModelState.AddModelError(nameof(vm.PhoneNumber), "Informe um telefone válido com DDD.");
                return View(vm);
            }

            if (await _userManager.Users.AnyAsync(u => u.CPF == cpf || u.PhoneNumber == cpf ||
                                                      u.PhoneNumber == "55" + cpf || u.PhoneNumber == "+55" + cpf))
                ModelState.AddModelError(nameof(vm.CPF), "CPF indisponível ou já associado a outra credencial.");

            if (await _userManager.Users.AnyAsync(u => u.PhoneNumber == phone || u.CPF == phone ||
                                                      u.PhoneNumber == "55" + phone || u.PhoneNumber == "+55" + phone))
                ModelState.AddModelError(nameof(vm.PhoneNumber), "Telefone indisponível ou já associado a outra credencial.");

            var email = string.IsNullOrWhiteSpace(vm.Email) ? null : vm.Email.Trim();
            if (email != null)
            {
                var normalized = _userManager.NormalizeEmail(email);
                if (await _userManager.Users.AnyAsync(u => u.NormalizedEmail == normalized))
                    ModelState.AddModelError(nameof(vm.Email), "E-mail já cadastrado.");
            }

            if (!ModelState.IsValid)
                return View(vm);

            var user = new ApplicationUser
            {
                UserName = cpf,
                CPF = cpf,
                Nome = vm.Nome.Trim(),
                PhoneNumber = phone,
                Email = email,
                EmailConfirmed = false,
                PhoneNumberConfirmed = false
            };

            // O Identity utiliza o mesmo BancoContext registrado em AddEntityFrameworkStores.
            // Se a atribuição do perfil falhar, a conta criada também será desfeita.
            await using var transaction = await _db.Database.BeginTransactionAsync(HttpContext.RequestAborted);
            try
            {
                var created = await _userManager.CreateAsync(user, vm.Password);
                if (!created.Succeeded)
                {
                    await transaction.RollbackAsync();
                    foreach (var error in created.Errors)
                        ModelState.AddModelError(string.Empty, error.Description);
                    return View(vm);
                }

                var assigned = await _userManager.AddToRoleAsync(user, role);
                if (!assigned.Succeeded)
                {
                    await transaction.RollbackAsync();
                    _logger.LogWarning("Não foi possível atribuir o perfil autorizado na criação da conta.");
                    ModelState.AddModelError(string.Empty, "Não foi possível atribuir o perfil. Nenhuma conta foi criada.");
                    return View(vm);
                }

                await transaction.CommitAsync(HttpContext.RequestAborted);
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning("Falha ao persistir a conta. Tipo: {ExceptionType}", ex.GetType().Name);
                ModelState.AddModelError(string.Empty, "Não foi possível salvar. Verifique se os dados já estão cadastrados.");
                return View(vm);
            }

            TempData["Sucesso"] = "Usuário criado com sucesso.";
            return RedirectToAction(nameof(Create));
        }
    }
}
