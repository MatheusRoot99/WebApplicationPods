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
using WebApplicationPods.Data;
using WebApplicationPods.Utils;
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
        private readonly BancoContext _db;

        public ContaController(
            SignInManager<ApplicationUser> signInManager,
            UserManager<ApplicationUser> userManager,
            IEmailSenderService emailSender,
            IConfiguration configuration,
            IWebHostEnvironment environment,
            ILogger<ContaController> logger,
            BancoContext db)
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _emailSender = emailSender;
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
            _db = db;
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
                    if (HasPortalRole(roles) && await EntregadorAcesso.PodeEntrarAsync(_db, user, roles, HttpContext.RequestAborted))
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
                // Remove qualquer tentativa anterior de autenticação.
                await _signInManager.SignOutAsync();

                HttpContext.Session.Remove("Mfa:UserId");
                HttpContext.Session.Remove("Mfa:Stamp");
                HttpContext.Session.Remove("Mfa:ReturnUrl");
                HttpContext.Session.Remove("Mfa:RememberMe");

                var user =
                    await EncontrarUsuarioPorCredencialAsync(
                        vm.TelefoneOuCpf);

                if (user == null)
                    return FalhaLogin(vm);

                var roles = await _userManager.GetRolesAsync(user);

                if (!HasPortalRole(roles) ||
                    !await EntregadorAcesso.PodeEntrarAsync(_db, user, roles, HttpContext.RequestAborted))
                    return FalhaLogin(vm);

                var mfaAtivado =
                    await _userManager.GetTwoFactorEnabledAsync(user);

                if (mfaAtivado)
                {
                    // Não permitir login apenas com senha quando
                    // a configuração do autenticador estiver inconsistente.
                    if (string.IsNullOrWhiteSpace(
                            await _userManager.GetAuthenticatorKeyAsync(user)))
                    {
                        return FalhaLogin(vm);
                    }

                    // Nesta versão não permitiremos lembrar dispositivos.
                    if (await _signInManager
                            .IsTwoFactorClientRememberedAsync(user))
                    {
                        await _signInManager.ForgetTwoFactorClientAsync();

                        return FalhaLogin(vm);
                    }
                }

                var result = await _signInManager.PasswordSignInAsync(
                    user,
                    vm.Senha,
                    vm.LembrarMe,
                    lockoutOnFailure: true);

                if (result.RequiresTwoFactor)
                {
                    // O Identity mantém a autenticação temporária.
                    // Ainda não existe uma sessão administrativa completa.
                    HttpContext.Session.SetInt32(
                        "Mfa:UserId", user.Id);

                    HttpContext.Session.SetString(
                        "Mfa:Stamp",
                        await _userManager.GetSecurityStampAsync(user));

                    HttpContext.Session.SetString(
                        "Mfa:ReturnUrl", returnUrl ?? string.Empty);

                    HttpContext.Session.SetInt32(
                        "Mfa:RememberMe", vm.LembrarMe ? 1 : 0);

                    return RedirectToAction(nameof(VerificarMfa));
                }

                if (!result.Succeeded)
                    return FalhaLogin(vm);

                // Proteção adicional contra login sem segundo fator.
                if (mfaAtivado)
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

        // ==========================================
        // SEGUNDA ETAPA DO LOGIN
        // ==========================================

        [HttpGet, AllowAnonymous, RequireHttps]
        public async Task<IActionResult> VerificarMfa()
        {
            var user = await ObterUsuarioMfaPendenteAsync();

            if (user == null)
            {
                await EncerrarSessaoAsync();

                return RedirectToAction(nameof(Login));
            }

            return View();
        }

        [HttpPost, AllowAnonymous, RequireHttps]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaLogin")]
        public async Task<IActionResult> VerificarMfa(
            string? codigo,
            bool recuperacao = false)
        {
            var user = await ObterUsuarioMfaPendenteAsync();

            if (user == null)
            {
                await EncerrarSessaoAsync();

                return RedirectToAction(nameof(Login));
            }

            if (string.IsNullOrWhiteSpace(codigo) ||
                codigo.Length > 64)
            {
                ModelState.AddModelError(
                    string.Empty,
                    "Informe um código válido.");

                return View();
            }

            var returnUrl =
                HttpContext.Session.GetString("Mfa:ReturnUrl");

            var lembrarMe =
                HttpContext.Session.GetInt32("Mfa:RememberMe") == 1;

            codigo = codigo.Trim().Replace(" ", "");

            Microsoft.AspNetCore.Identity.SignInResult resultado;

            if (recuperacao)
            {
                // Cada código de recuperação pode ser usado uma vez.
                resultado = await _signInManager
                    .TwoFactorRecoveryCodeSignInAsync(codigo);

                // No fluxo de recuperação, controlar também
                // as tentativas com códigos incorretos.
                if (!resultado.Succeeded &&
                    !resultado.IsLockedOut &&
                    !resultado.IsNotAllowed)
                {
                    var falha = await _userManager.AccessFailedAsync(user);

                    if (!falha.Succeeded)
                    {
                        await EncerrarSessaoAsync();

                        return RedirectToAction(nameof(Login));
                    }
                }
            }
            else
            {
                codigo = codigo.Replace("-", "");

                if (codigo.Length != 6 ||
                    !codigo.All(c => c >= '0' && c <= '9'))
                {
                    ModelState.AddModelError(
                        string.Empty,
                        "Informe o código de seis dígitos.");

                    return View();
                }

                resultado = await _signInManager
                    .TwoFactorAuthenticatorSignInAsync(
                        codigo,
                        lembrarMe,
                        rememberClient: false);
            }

            if (!resultado.Succeeded)
            {
                if (resultado.IsLockedOut ||
                    resultado.IsNotAllowed ||
                    await _userManager.IsLockedOutAsync(user))
                {
                    await EncerrarSessaoAsync();

                    TempData["Erro"] =
                        "Não foi possível entrar. " +
                        "Tente novamente mais tarde.";

                    return RedirectToAction(nameof(Login));
                }

                ModelState.AddModelError(
                    string.Empty,
                    "Código inválido ou expirado.");

                return View();
            }

            HttpContext.Session.Remove("Mfa:UserId");
            HttpContext.Session.Remove("Mfa:Stamp");
            HttpContext.Session.Remove("Mfa:ReturnUrl");
            HttpContext.Session.Remove("Mfa:RememberMe");

            var roles = await _userManager.GetRolesAsync(user);

            if (!HasPortalRole(roles) ||
                !await EntregadorAcesso.PodeEntrarAsync(_db, user, roles, HttpContext.RequestAborted))
            {
                await EncerrarSessaoAsync();

                return RedirectToAction(nameof(Login));
            }

            return RedirectToPortal(roles, returnUrl);
        }

        // ==========================================
        // VALIDAR AUTENTICAÇÃO TEMPORÁRIA
        // ==========================================

        private async Task<ApplicationUser?>
            ObterUsuarioMfaPendenteAsync()
        {
            var user = await _signInManager
                .GetTwoFactorAuthenticationUserAsync();

            if (user == null)
                return null;

            var pendingUserId =
                HttpContext.Session.GetInt32("Mfa:UserId");

            var pendingStamp =
                HttpContext.Session.GetString("Mfa:Stamp");

            if (pendingUserId != user.Id ||
                string.IsNullOrWhiteSpace(pendingStamp))
            {
                return null;
            }

            var currentStamp =
                await _userManager.GetSecurityStampAsync(user);

            if (!string.Equals(
                    pendingStamp,
                    currentStamp,
                    StringComparison.Ordinal))
            {
                return null;
            }

            if (!await _userManager.GetTwoFactorEnabledAsync(user))
                return null;

            if (await _userManager.IsLockedOutAsync(user))
                return null;

            var roles = await _userManager.GetRolesAsync(user);

            return HasPortalRole(roles) &&
                await EntregadorAcesso.PodeEntrarAsync(_db, user, roles, HttpContext.RequestAborted) ? user : null;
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
