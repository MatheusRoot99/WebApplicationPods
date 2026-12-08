using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Mail;
using System.Text;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.ViewModels;

namespace WebApplicationPods.Controllers
{
    [Route("Conta/Email")]
    [Authorize(Roles = "Admin,Lojista,Entregador")]
    [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
    public sealed class ContaEmailController : Controller
    {
        private const string LinkInvalido =
            "Link inválido ou expirado. Entre na sua conta e solicite um novo e-mail.";

        private readonly UserManager<ApplicationUser> _users;
        private readonly IEmailSenderService _emailSender;
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<ContaEmailController> _logger;

        public ContaEmailController(
            UserManager<ApplicationUser> users,
            IEmailSenderService emailSender,
            IConfiguration configuration,
            IWebHostEnvironment environment,
            ILogger<ContaEmailController> logger)
        {
            _users = users;
            _emailSender = emailSender;
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        [HttpGet("")]
        public async Task<IActionResult> Index()
        {
            var user = await _users.GetUserAsync(User);

            if (user == null)
                return Challenge();

            var emailValido = EmailValido(user.Email);

            var emailUnico =
                emailValido && await EmailUnicoAsync(user);

            return View(new SegurancaEmailViewModel
            {
                Email = user.Email,
                Confirmado = emailUnico && user.EmailConfirmed,
                PodeEnviar = emailUnico && !user.EmailConfirmed,
                EmailIndisponivel = !emailUnico
            });
        }

        [HttpPost("Enviar")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaRecuperacao")]
        public async Task<IActionResult> Enviar()
        {
            var user = await _users.GetUserAsync(User);

            if (user == null)
                return Challenge();

            if (!EmailValido(user.Email) ||
                !await EmailUnicoAsync(user))
            {
                TempData["EmailErro"] =
                    "O endereço cadastrado precisa ser válido e exclusivo. " +
                    "Procure o responsável pela conta.";

                return RedirectToAction(nameof(Index));
            }

            if (user.EmailConfirmed)
            {
                TempData["EmailSucesso"] =
                    "Seu e-mail já está confirmado.";

                return RedirectToAction(nameof(Index));
            }

            try
            {
                var token =
                    await _users.GenerateEmailConfirmationTokenAsync(user);

                var encodedToken = WebEncoders.Base64UrlEncode(
                    Encoding.UTF8.GetBytes(token));

                var link = CriarLink(
                    user.Id,
                    user.Email!,
                    encodedToken);

                if (link == null)
                {
                    _logger.LogWarning(
                        "Confirmação de e-mail indisponível: " +
                        "Auth:PublicBaseUrl inválida.");

                    TempData["EmailErro"] =
                        "O envio está indisponível. " +
                        "Tente novamente mais tarde.";

                    return RedirectToAction(nameof(Index));
                }

                await _emailSender.SendAsync(
                    user.Email!,
                    "Confirme seu e-mail",
                    $"<p>Olá {WebUtility.HtmlEncode(user.Nome)},</p>" +
                    "<p>Confirme seu endereço para habilitar a recuperação de senha.</p>" +
                    $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">Confirmar e-mail</a></p>" +
                    "<p>Se você não solicitou esta confirmação, ignore esta mensagem.</p>"
                );

                TempData["EmailSucesso"] =
                    "E-mail enviado. Confira sua caixa de entrada e o spam.";
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Falha no envio de confirmação. Tipo: {ExceptionType}",
                    ex.GetType().Name);

                TempData["EmailErro"] =
                    "Não foi possível enviar o e-mail. " +
                    "Tente novamente mais tarde.";
            }

            return RedirectToAction(nameof(Index));
        }

        // Abrir o link não altera a conta.
        // Scanners de segurança de e-mail podem acessar GET.
        [HttpGet("Confirmar")]
        [AllowAnonymous]
        public IActionResult Confirmar(
            int userId,
            string? email,
            string? token)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";

            if (!ModelState.IsValid ||
                !EntradaValida(userId, email, token))
            {
                return View(new ConfirmacaoEmailViewModel
                {
                    Mensagem = LinkInvalido
                });
            }

            return View(new ConfirmacaoEmailViewModel
            {
                UserId = userId,
                Email = email!,
                Token = token!,
                ExibirFormulario = true
            });
        }

        [HttpPost("Confirmar")]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaRecuperacao")]
        public async Task<IActionResult> ConfirmarPost(
            int userId,
            string? email,
            string? token)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";

            if (!ModelState.IsValid ||
                !EntradaValida(userId, email, token))
            {
                return Resultado(false);
            }

            string decodedToken;

            try
            {
                decodedToken = new UTF8Encoding(false, true)
                    .GetString(WebEncoders.Base64UrlDecode(token!));
            }
            catch (Exception ex)
                when (ex is FormatException or ArgumentException)
            {
                return Resultado(false);
            }

            try
            {
                var user = await _users.FindByIdAsync(
                    userId.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));

                if (user == null ||
                    !EmailValido(user.Email) ||
                    !string.Equals(
                        _users.NormalizeEmail(user.Email),
                        _users.NormalizeEmail(email),
                        StringComparison.Ordinal) ||
                    !await EmailUnicoAsync(user))
                {
                    return Resultado(false);
                }

                // O Identity verifica o token, a conta,
                // a validade e o Security Stamp.
                var result = await _users.ConfirmEmailAsync(
                    user,
                    decodedToken);

                return Resultado(result.Succeeded);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Falha na confirmação de e-mail. Tipo: {ExceptionType}",
                    ex.GetType().Name);

                return Resultado(false);
            }
        }

        private IActionResult Resultado(bool confirmado)
        {
            ModelState.Clear();

            return View("Confirmar", new ConfirmacaoEmailViewModel
            {
                Confirmado = confirmado,
                Mensagem = confirmado
                    ? "E-mail confirmado com sucesso."
                    : LinkInvalido
            });
        }

        private async Task<bool> EmailUnicoAsync(
            ApplicationUser user)
        {
            var normalizado = _users.NormalizeEmail(user.Email);

            if (string.IsNullOrWhiteSpace(normalizado))
                return false;

            var ids = await _users.Users
                .AsNoTracking()
                .Where(u => u.NormalizedEmail == normalizado)
                .Select(u => u.Id)
                .Take(2)
                .ToListAsync(HttpContext.RequestAborted);

            return ids.Count == 1 && ids[0] == user.Id;
        }

        private string? CriarLink(
            int userId,
            string email,
            string token)
        {
            if (!Uri.TryCreate(
                    _configuration["Auth:PublicBaseUrl"],
                    UriKind.Absolute,
                    out var origin) ||
                !string.IsNullOrEmpty(origin.UserInfo) ||
                !string.IsNullOrEmpty(origin.Query) ||
                !string.IsNullOrEmpty(origin.Fragment) ||
                origin.AbsolutePath != "/")
            {
                return null;
            }

            if (origin.Scheme != Uri.UriSchemeHttps &&
                !(_environment.IsDevelopment() &&
                  origin.IsLoopback &&
                  origin.Scheme == Uri.UriSchemeHttp))
            {
                return null;
            }

            var path = Url.Action(
                nameof(Confirmar),
                "ContaEmail",
                new
                {
                    area = "",
                    userId,
                    email,
                    token
                });

            if (string.IsNullOrWhiteSpace(path) ||
                !path.StartsWith('/') ||
                !Url.IsLocalUrl(path))
            {
                return null;
            }

            return origin.GetLeftPart(UriPartial.Authority) + path;
        }

        private static bool EmailValido(string? email)
        {
            return !string.IsNullOrWhiteSpace(email) &&
                   email.Length <= 254 &&
                   MailAddress.TryCreate(email, out var address) &&
                   string.Equals(
                       address.Address,
                       email,
                       StringComparison.OrdinalIgnoreCase);
        }

        private static bool EntradaValida(
            int userId,
            string? email,
            string? token)
        {
            return userId > 0 &&
                   EmailValido(email) &&
                   !string.IsNullOrWhiteSpace(token) &&
                   token.Length <= 4096;
        }
    }
}
