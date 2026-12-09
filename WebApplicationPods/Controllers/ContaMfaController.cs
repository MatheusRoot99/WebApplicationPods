using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.ViewModels;

namespace WebApplicationPods.Controllers
{
    [Authorize(Roles = "Admin,Lojista,Entregador")]
    [Route("Conta/Mfa")]
    [RequireHttps]
    [ResponseCache(
        Location = ResponseCacheLocation.None,
        NoStore = true)]
    public sealed class ContaMfaController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly BancoContext _db;

        public ContaMfaController(
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            BancoContext db)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _db = db;
        }

        // ==========================================
        // STATUS DA AUTENTICAÇÃO EM DOIS FATORES
        // ==========================================

        [HttpGet("")]
        public async Task<IActionResult> Index()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
                return Challenge();

            var ativado =
                await _userManager.GetTwoFactorEnabledAsync(user);

            var model = new MfaViewModel
            {
                Ativado = ativado,

                CodigosRestantes = ativado
                    ? await _userManager.CountRecoveryCodesAsync(user)
                    : 0
            };

            return View(model);
        }

        // ==========================================
        // PREPARAR AUTENTICADOR
        // ==========================================

        [HttpPost("Configurar")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaRecuperacao")]
        public async Task<IActionResult> Configurar(string? senha)
        {
            var user = await _signInManager.ValidateSecurityStampAsync(User);

            if (user == null)
            {
                await _signInManager.SignOutAsync();

                HttpContext.Session.Clear();

                return RedirectToAction("Login", "Conta");
            }

            // Nunca revelar a chave de um autenticador ativo.
            if (await _userManager.GetTwoFactorEnabledAsync(user))
                return RedirectToAction(nameof(Index));

            if (!await ValidarSenhaAsync(user, senha))
            {
                return Falha(
                    "Não foi possível validar sua senha. " +
                    "Confira os dados ou tente novamente mais tarde.");
            }

            var chave =
                await _userManager.GetAuthenticatorKeyAsync(user);

            if (string.IsNullOrWhiteSpace(chave))
            {
                var resultado =
                    await _userManager.ResetAuthenticatorKeyAsync(user);

                if (!resultado.Succeeded)
                {
                    return Falha(
                        "Não foi possível gerar a chave do autenticador.");
                }

                chave =
                    await _userManager.GetAuthenticatorKeyAsync(user);

                // A geração da chave altera o Security Stamp.
                await _signInManager.RefreshSignInAsync(user);
            }

            if (string.IsNullOrWhiteSpace(chave))
                return Falha("Chave do autenticador indisponível.");

            var issuer = "Sistema Conveniencia";
            var conta = user.Email ?? $"Conta-{user.Id}";

            var uri =
                $"otpauth://totp/{Uri.EscapeDataString(issuer)}:" +
                $"{Uri.EscapeDataString(conta)}" +
                $"?secret={Uri.EscapeDataString(chave)}" +
                $"&issuer={Uri.EscapeDataString(issuer)}" +
                "&digits=6&period=30";

            using var generator =
                new global::QRCoder.QRCodeGenerator();

            using var qrData = generator.CreateQrCode(
                uri,
                global::QRCoder.QRCodeGenerator.ECCLevel.M);

            using var qrCode =
                new global::QRCoder.PngByteQRCode(qrData);

            var imagem =
                Convert.ToBase64String(qrCode.GetGraphic(8));

            Response.Headers["Referrer-Policy"] = "no-referrer";

            return View("Configurar", new ConfigurarMfaViewModel
            {
                Chave = chave,
                QrCodeBase64 = imagem
            });
        }

        // ==========================================
        // ATIVAR AUTENTICAÇÃO EM DOIS FATORES
        // ==========================================

        [HttpPost("Ativar")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaLogin")]
        public async Task<IActionResult> Ativar(
            string? senha,
            string? codigo)
        {
            var user = await _signInManager.ValidateSecurityStampAsync(User);

            if (user == null)
            {
                await _signInManager.SignOutAsync();

                HttpContext.Session.Clear();

                return RedirectToAction("Login", "Conta");
            }

            if (await _userManager.GetTwoFactorEnabledAsync(user))
                return RedirectToAction(nameof(Index));

            if (!await ValidarSenhaAsync(user, senha))
            {
                return Falha(
                    "Não foi possível validar sua senha.");
            }

            if (string.IsNullOrWhiteSpace(
                    await _userManager.GetAuthenticatorKeyAsync(user)))
            {
                return Falha(
                    "Configure o autenticador antes de ativá-lo.");
            }

            var codigoNormalizado = (codigo ?? string.Empty)
                .Trim()
                .Replace(" ", "")
                .Replace("-", "");

            if (codigoNormalizado.Length != 6 ||
                !codigoNormalizado.All(c => c >= '0' && c <= '9'))
            {
                return Falha(
                    "Informe um código válido de seis dígitos.");
            }

            var codigoValido =
                await _userManager.VerifyTwoFactorTokenAsync(
                    user,
                    _userManager.Options.Tokens.AuthenticatorTokenProvider,
                    codigoNormalizado);

            if (!codigoValido)
            {
                await RegistrarFalhaMfaAsync(user);

                return Falha(
                    "Código inválido. Confira o autenticador " +
                    "e tente novamente.");
            }

            string[] codigos;

            // Ativação e geração dos códigos devem ser
            // confirmadas juntas no banco.
            await using (var transaction =
                await _db.Database.BeginTransactionAsync())
            {
                if (!await _userManager.GetLockoutEnabledAsync(user))
                {
                    var lockoutResult =
                        await _userManager.SetLockoutEnabledAsync(
                            user, true);

                    if (!lockoutResult.Succeeded)
                        return Falha("Não foi possível ativar a proteção.");
                }

                var resultado =
                    await _userManager.SetTwoFactorEnabledAsync(
                        user, true);

                if (!resultado.Succeeded)
                {
                    return Falha(
                        "Não foi possível ativar a autenticação.");
                }

                var recoveryCodes =
                    await _userManager
                        .GenerateNewTwoFactorRecoveryCodesAsync(
                            user, 10);

                codigos = recoveryCodes?.ToArray()
                    ?? Array.Empty<string>();

                if (codigos.Length != 10)
                {
                    return Falha(
                        "Não foi possível gerar os códigos de recuperação.");
                }

                var resetResult = await _userManager.ResetAccessFailedCountAsync(user);

                if (!resetResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível concluir a ativação.");
                }

                await transaction.CommitAsync();
            }

            // Obriga um novo login, desta vez com segundo fator.
            await _signInManager.ForgetTwoFactorClientAsync();
            await _signInManager.SignOutAsync();

            HttpContext.Session.Clear();

            Response.Headers["Referrer-Policy"] = "no-referrer";

            // Os códigos são exibidos somente nesta resposta.
            return View("CodigosRecuperacao", codigos);
        }

        // ==========================================
        // RENOVAR CÓDIGOS DE RECUPERAÇÃO
        // ==========================================

        [HttpPost("RenovarCodigos")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaLogin")]
        public async Task<IActionResult> RenovarCodigos(
            [FromForm] string? senha,
            [FromForm] string? codigo)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";

            var user = await _signInManager
                .ValidateSecurityStampAsync(User);

            if (user == null)
            {
                await _signInManager.SignOutAsync();

                HttpContext.Session.Clear();

                return RedirectToAction("Login", "Conta");
            }

            if (!await _userManager.GetTwoFactorEnabledAsync(user))
            {
                return Falha(
                    "A autenticação em dois fatores não está ativa.");
            }

            if (!await ValidarSenhaAsync(user, senha))
            {
                return Falha(
                    "Não foi possível validar suas credenciais.");
            }

            var codigoNormalizado = (codigo ?? string.Empty)
                .Trim()
                .Replace(" ", "")
                .Replace("-", "");

            if (codigoNormalizado.Length != 6 ||
                !codigoNormalizado.All(c => c >= '0' && c <= '9'))
            {
                return Falha(
                    "Informe um código válido de seis dígitos.");
            }

            var codigoValido =
                await _userManager.VerifyTwoFactorTokenAsync(
                    user,
                    _userManager.Options.Tokens.AuthenticatorTokenProvider,
                    codigoNormalizado);

            if (!codigoValido)
            {
                await RegistrarFalhaMfaAsync(user);

                return Falha(
                    "Código inválido ou expirado.");
            }

            string[] novosCodigos;

            await using (var transaction =
                await _db.Database.BeginTransactionAsync())
            {
                var recoveryCodes = await _userManager
                    .GenerateNewTwoFactorRecoveryCodesAsync(user, 10);

                novosCodigos = recoveryCodes?.ToArray()
                    ?? Array.Empty<string>();

                if (novosCodigos.Length != 10)
                {
                    return Falha(
                        "Não foi possível gerar novos códigos.");
                }

                var resetResult =
                    await _userManager.ResetAccessFailedCountAsync(user);

                if (!resetResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível concluir a operação.");
                }

                var stampResult =
                    await _userManager.UpdateSecurityStampAsync(user);

                if (!stampResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível atualizar a segurança da conta.");
                }

                await transaction.CommitAsync();
            }

            await _signInManager.ForgetTwoFactorClientAsync();

            await _signInManager.SignOutAsync();

            HttpContext.Session.Clear();

            ViewData["CodigosRenovados"] = true;

            return View("CodigosRecuperacao", novosCodigos);
        }


        // ==========================================
        // MÉTODOS AUXILIARES
        // ==========================================

        private async Task<bool> ValidarSenhaAsync(
    ApplicationUser user,
    string? senha)
        {
            if (string.IsNullOrWhiteSpace(senha) ||
                senha.Length > 1024)
            {
                return false;
            }

            if (!await _signInManager.CanSignInAsync(user))
            {
                return false;
            }

            if (!await _userManager.GetLockoutEnabledAsync(user))
            {
                var resultado =
                    await _userManager.SetLockoutEnabledAsync(
                        user, true);

                if (!resultado.Succeeded)
                    return false;
            }

            if (await _userManager.IsLockedOutAsync(user))
            {
                return false;
            }

            var senhaValida =
                await _userManager.CheckPasswordAsync(
                    user, senha);

            if (!senhaValida)
            {
                await RegistrarFalhaMfaAsync(user);

                return false;
            }

            // Não reinicia o contador neste momento.
            // A operação ainda precisa validar o autenticador.

            return true;
        }

        private async Task RegistrarFalhaMfaAsync(ApplicationUser user)
        {
            var resultado =
                await _userManager.AccessFailedAsync(user);

            if (!resultado.Succeeded ||
                await _userManager.IsLockedOutAsync(user))
            {
                await _signInManager.ForgetTwoFactorClientAsync();

                await _signInManager.SignOutAsync();

                HttpContext.Session.Clear();
            }
        }


        private IActionResult Falha(string mensagem)
        {
            TempData["MfaErro"] = mensagem;

            return RedirectToAction(nameof(Index));
        }
    }
}
