using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Threading.Tasks;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.ViewModels;

namespace WebApplicationPods.Controllers
{
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public class ContaController : Controller
    {
        private const string LoginInvalido = "Não foi possível entrar. Confira seus dados ou tente novamente mais tarde.";
        private const string ResetInvalido = "Link inválido ou expirado. Solicite uma nova redefinição.";

        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IEmailSenderService _emailSender;
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<ContaController> _logger;

        public ContaController(
            SignInManager<ApplicationUser> signInManager,
            UserManager<ApplicationUser> userManager,
            IEmailSenderService emailSender,
            IConfiguration configuration,
            IWebHostEnvironment environment,
            ILogger<ContaController> logger)
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _emailSender = emailSender;
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        [HttpGet, AllowAnonymous]
        public async Task<IActionResult> Login(string? returnUrl = null)
        {
            returnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null;

            if (User.Identity?.IsAuthenticated == true)
            {
                var user = await _userManager.GetUserAsync(User);
                if (user != null)
                {
                    var roles = await _userManager.GetRolesAsync(user);
                    if (HasPortalRole(roles))
                        return RedirectToPortal(roles, returnUrl);
                }

                await EncerrarSessaoAsync();
            }

            ViewData["ReturnUrl"] = returnUrl;
            return View(new LoginViewModel { ReturnUrl = returnUrl });
        }

        [HttpPost, AllowAnonymous, ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaLogin")]
        public async Task<IActionResult> Login(LoginViewModel vm, string? returnUrl = null)
        {
            returnUrl = !string.IsNullOrWhiteSpace(returnUrl) ? returnUrl : vm.ReturnUrl;
            returnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null;
            vm.ReturnUrl = returnUrl;
            ViewData["ReturnUrl"] = returnUrl;
            // O model binder conserva o valor original do campo oculto.
            ModelState.Remove(nameof(LoginViewModel.ReturnUrl));

            if (!ModelState.IsValid)
                return View(vm);

            try
            {
                var user = await EncontrarUsuarioPorCredencialAsync(vm.TelefoneOuCpf);
                if (user == null)
                    return FalhaLogin(vm);

                var result = await _signInManager.PasswordSignInAsync(
                    user, vm.Senha, vm.LembrarMe, lockoutOnFailure: true);

                // MFA ainda não tem uma tela própria neste projeto.
                // Nunca converta RequiresTwoFactor em um login completo.
                if (result.RequiresTwoFactor)
                {
                    await _signInManager.SignOutAsync();
                    ModelState.AddModelError(string.Empty,
                        "Esta conta exige verificação adicional. Entre em contato com o administrador.");
                    return View(vm);
                }

                if (!result.Succeeded)
                    return FalhaLogin(vm);

                var roles = await _userManager.GetRolesAsync(user);
                if (!HasPortalRole(roles))
                {
                    await EncerrarSessaoAsync();
                    return FalhaLogin(vm);
                }

                return RedirectToPortal(roles, returnUrl);
            }
            catch (Exception ex)
            {
                // Não registrar credencial, senha, token ou mensagem de exceção.
                _logger.LogWarning("Falha no fluxo de login. Tipo: {ExceptionType}", ex.GetType().Name);
                await EncerrarSessaoAsync();
                return FalhaLogin(vm);
            }
        }

        private IActionResult FalhaLogin(LoginViewModel vm)
        {
            ModelState.AddModelError(string.Empty, LoginInvalido);
            return View("Login", vm);
        }

        private static bool HasPortalRole(System.Collections.Generic.IList<string> roles)
            => roles.Any(role => role.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                              || role.Equals("Lojista", StringComparison.OrdinalIgnoreCase)
                              || role.Equals("Entregador", StringComparison.OrdinalIgnoreCase));

        private IActionResult RedirectToPortal(System.Collections.Generic.IList<string> roles, string? returnUrl)
        {
            var isAdmin = roles.Contains("Admin", StringComparer.OrdinalIgnoreCase);
            var isLojista = roles.Contains("Lojista", StringComparer.OrdinalIgnoreCase);
            var isEntregador = roles.Contains("Entregador", StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) &&
                IsReturnUrlCompatibleWithRole(returnUrl, isAdmin, isLojista, isEntregador))
            {
                return LocalRedirect(returnUrl);
            }

            if (isAdmin)
                return RedirectToAction("Index", "Lojistas", new { area = "Admin" });
            if (isLojista)
                return RedirectToAction("Index", "Dashboard", new { area = "PainelLojista" });
            if (isEntregador)
                return RedirectToAction("Index", "Entregador", new { area = "" });

            return RedirectToAction("Index", "Home", new { area = "" });
        }

        private static bool IsReturnUrlCompatibleWithRole(string returnUrl, bool isAdmin, bool isLojista, bool isEntregador)
        {
            // Só a parte do caminho é utilizada para verificar o portal.
            var path = returnUrl.Split('?', '#')[0];
            if (!path.StartsWith("/", StringComparison.Ordinal) ||
                path.Contains('%') || path.Contains('\\') || path.Contains("//", StringComparison.Ordinal) ||
                path.Split('/').Any(segment => segment is "." or ".."))
                return false;

            static bool DentroDoPortal(string path, string prefix) =>
                path.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

            return (isAdmin && DentroDoPortal(path, "/Admin")) ||
                   (isLojista && DentroDoPortal(path, "/PainelLojista")) ||
                   (isEntregador && DentroDoPortal(path, "/Entregador"));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await EncerrarSessaoAsync();
            return RedirectToAction("Login", "Conta", new { area = "" });
        }

        private async Task EncerrarSessaoAsync()
        {
            await _signInManager.SignOutAsync();
            HttpContext.Session.Clear();
            Response.Cookies.Delete("Pods.Auth");
            Response.Cookies.Delete("Pods.AntiForgery");
            Response.Cookies.Delete("SitePods.Session");
        }

        [HttpGet, AllowAnonymous]
        public IActionResult AcessoNegado() => View();

        [HttpGet, AllowAnonymous]
        public IActionResult ForgotPassword() => View(new ForgotPasswordViewModel());

        [HttpPost, AllowAnonymous, ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaRecuperacao")]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel vm)
        {
            if (!ModelState.IsValid)
                return View(vm);

            try
            {
                var user = await EncontrarEmailUnicoAsync(vm.Email);
                // Um endereço não confirmado ou ambíguo não comprova a titularidade.
                if (user != null && !string.IsNullOrWhiteSpace(user.Email) &&
                    await _userManager.IsEmailConfirmedAsync(user))
                {
                    var token = await _userManager.GeneratePasswordResetTokenAsync(user);
                    var link = CriarLinkRedefinicao(user.Email, token);
                    if (link != null)
                    {
                        var safeName = WebUtility.HtmlEncode(user.Nome);
                        var safeLink = WebUtility.HtmlEncode(link);
                        await _emailSender.SendAsync(user.Email, "Redefinição de senha",
                            $"<p>Olá {safeName},</p><p>Para redefinir sua senha, utilize o link:</p>" +
                            $"<p><a href=\"{safeLink}\">Redefinir senha</a></p>" +
                            "<p>Se não solicitou esta alteração, ignore este e-mail.</p>");
                    }
                    else
                    {
                        _logger.LogWarning("Recuperação indisponível: configure Auth:PublicBaseUrl com uma origem confiável.");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Falha na solicitação de recuperação. Tipo: {ExceptionType}", ex.GetType().Name);
            }

            // Mesma resposta para conta inexistente, não confirmada, duplicada ou falha de envio.
            return RedirectToAction(nameof(ForgotPasswordConfirmation));
        }

        private string? CriarLinkRedefinicao(string email, string token)
        {
            var configured = _configuration["Auth:PublicBaseUrl"];
            if (!Uri.TryCreate(configured, UriKind.Absolute, out var origin) ||
                !string.IsNullOrEmpty(origin.UserInfo) || !string.IsNullOrEmpty(origin.Query) ||
                !string.IsNullOrEmpty(origin.Fragment) || origin.AbsolutePath != "/")
                return null;

            var isHttps = origin.Scheme == Uri.UriSchemeHttps;
            var isLocalHttp = _environment.IsDevelopment() && origin.IsLoopback &&
                              origin.Scheme == Uri.UriSchemeHttp;
            if (!isHttps && !isLocalHttp)
                return null;

            var path = Url.Action(nameof(ResetPassword), "Conta", new { area = "", email, token });
            if (string.IsNullOrWhiteSpace(path) || !Url.IsLocalUrl(path) || !path.StartsWith('/'))
                return null;

            // Não usar Request.Host nem Request.Scheme para formar o domínio do link.
            return origin.GetLeftPart(UriPartial.Authority) + path;
        }

        [HttpGet, AllowAnonymous]
        public IActionResult ForgotPasswordConfirmation() => View();

        [HttpGet, AllowAnonymous]
        public IActionResult ResetPassword(string? email, string? token)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(token))
                return RedirectToAction(nameof(ForgotPassword));

            return View(new ResetPasswordViewModel { Email = email, Token = token });
        }

        [HttpPost, AllowAnonymous, ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaRecuperacao")]
        public async Task<IActionResult> ResetPassword(ResetPasswordViewModel vm)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";
            if (!ModelState.IsValid)
                return View(vm);

            var user = await EncontrarEmailUnicoAsync(vm.Email);
            if (user == null || !await _userManager.IsEmailConfirmedAsync(user))
            {
                ModelState.AddModelError(string.Empty, ResetInvalido);
                return View(vm);
            }

            var result = await _userManager.ResetPasswordAsync(user, vm.Token, vm.Password);
            if (result.Succeeded)
                return RedirectToAction(nameof(ResetPasswordConfirmation));

            // Nunca devolver detalhes do token ou do estado da conta.
            if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken)))
            {
                ModelState.AddModelError(string.Empty, ResetInvalido);
                return View(vm);
            }

            // Somente as mensagens da política de senha são relevantes para o formulário.
            var passwordErrors = result.Errors.Where(e => e.Code.StartsWith("Password", StringComparison.Ordinal)).ToList();
            if (passwordErrors.Count == 0)
                ModelState.AddModelError(string.Empty, ResetInvalido);
            else
                foreach (var error in passwordErrors)
                    ModelState.AddModelError(nameof(vm.Password), error.Description);

            return View(vm);
        }

        [HttpGet, AllowAnonymous]
        public IActionResult ResetPasswordConfirmation() => View();

        private async Task<ApplicationUser?> EncontrarEmailUnicoAsync(string? email)
        {
            email = email?.Trim();
            if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !IsValidEmail(email))
                return null;

            var normalized = _userManager.NormalizeEmail(email);
            if (string.IsNullOrEmpty(normalized))
                return null;

            // RequireUniqueEmail está desativado no projeto atual. Não escolher uma conta arbitrariamente.
            var matches = await _userManager.Users
                .Where(u => u.NormalizedEmail == normalized)
                .Take(2)
                .ToListAsync(HttpContext.RequestAborted);

            return matches.Count == 1 ? matches[0] : null;
        }

        private async Task<ApplicationUser?> EncontrarUsuarioPorCredencialAsync(string? value)
        {
            value = value?.Trim();
            if (string.IsNullOrWhiteSpace(value) || value.Length > 254)
                return null;

            // Primeiro e-mail; dígitos presentes em um e-mail não são CPF ou telefone.
            if (IsValidEmail(value))
                return await EncontrarEmailUnicoAsync(value);

            if (value.Any(c => !(c >= '0' && c <= '9') &&
                               c != '.' && c != '-' && c != '(' && c != ')' && c != '+' && !char.IsWhiteSpace(c)))
                return null;

            var digits = new string(value.Where(c => c >= '0' && c <= '9').ToArray());
            var phone = digits;
            if ((phone.Length is 12 or 13) && phone.StartsWith("55", StringComparison.Ordinal))
                phone = phone[2..];

            var isCpf = digits.Length == 11;
            var isPhone = phone.Length is 10 or 11;
            if (!isCpf && !isPhone)
                return null;

            // CPF e telefone podem coincidir entre contas diferentes: nesse caso, não autenticar.
            var matches = await _userManager.Users
                .Where(u => (isCpf && u.CPF == digits) ||
                            (isPhone && (u.PhoneNumber == phone || u.PhoneNumber == "55" + phone || u.PhoneNumber == "+55" + phone)))
                .Take(2)
                .ToListAsync(HttpContext.RequestAborted);

            return matches.Count == 1 ? matches[0] : null;
        }

        private static bool IsValidEmail(string value) =>
            MailAddress.TryCreate(value, out var address) &&
            address.Address.Equals(value, StringComparison.OrdinalIgnoreCase);
    }
}
