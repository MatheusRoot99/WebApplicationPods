using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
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

        private const string Issuer = "Sistema Conveniencia";

        private const string SessionUserId =
            "Mfa:Configuracao:UserId";

        private const string SessionHash =
            "Mfa:Configuracao:Hash";

        private const string SessionStamp =
            "Mfa:Configuracao:Stamp";

        private const string SessionExpiracao =
            "Mfa:Configuracao:Expiracao";

        private const int QuantidadeCodigosRecuperacao = 10;

        private const int ValidadeConfiguracaoMinutos = 10;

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
            var user = await _signInManager
                .ValidateSecurityStampAsync(User);

            if (user == null)
            {
                return await EncerrarSessaoAsync();
            }

            var ativado =
                await _userManager.GetTwoFactorEnabledAsync(user);

            var model = new MfaViewModel
            {
                Ativado = ativado,

                CodigosRestantes = ativado
                    ? await _userManager
                        .CountRecoveryCodesAsync(user)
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
        public async Task<IActionResult> Configurar(
            [FromForm] string? senha)
        {
            var user = await _signInManager
                .ValidateSecurityStampAsync(User);

            if (user == null)
            {
                return await EncerrarSessaoAsync();
            }

            // Nunca redefinir a chave de um autenticador ativo.
            if (await _userManager.GetTwoFactorEnabledAsync(user))
            {
                return RedirectToAction(nameof(Index));
            }

            if (!await ValidarSenhaAsync(user, senha))
            {
                return Falha(
                    "Não foi possível validar sua senha. " +
                    "Confira os dados ou tente novamente mais tarde.");
            }

            // Remove qualquer configuração pendente anterior.
            LimparConfiguracaoMfa();

            // Gera uma nova chave para esta configuração.
            var resultado =
                await _userManager.ResetAuthenticatorKeyAsync(user);

            if (!resultado.Succeeded)
            {
                return Falha(
                    "Não foi possível gerar a chave do autenticador.");
            }

            var chave =
                await _userManager.GetAuthenticatorKeyAsync(user);

            if (string.IsNullOrWhiteSpace(chave))
            {
                return Falha(
                    "Chave do autenticador indisponível.");
            }

            // A redefinição da chave altera o Security Stamp.
            // Atualiza o cookie da sessão atual.
            await _signInManager.RefreshSignInAsync(user);

            var hashChave = GerarHashChave(chave);

            var stamp =
                await _userManager.GetSecurityStampAsync(user);

            var expiracao = DateTimeOffset.UtcNow
                .AddMinutes(ValidadeConfiguracaoMinutos)
                .ToUnixTimeSeconds();

            // Vincula a configuração à sessão atual.
            HttpContext.Session.SetInt32(
                SessionUserId,
                user.Id);

            HttpContext.Session.SetString(
                SessionHash,
                hashChave);

            HttpContext.Session.SetString(
                SessionStamp,
                stamp);

            HttpContext.Session.SetString(
                SessionExpiracao,
                expiracao.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));



            return ExibirConfiguracaoMfa(user, chave);
        }

        // ==========================================
        // ATIVAR AUTENTICAÇÃO EM DOIS FATORES
        // ==========================================

        [HttpPost("Ativar")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("ContaLogin")]
        public async Task<IActionResult> Ativar(
            [FromForm] string? senha,
            [FromForm] string? codigo)
        {
            var user = await _signInManager
                .ValidateSecurityStampAsync(User);

            if (user == null)
            {
                return await EncerrarSessaoAsync();
            }

            // Impede uma segunda ativação.
            if (await _userManager.GetTwoFactorEnabledAsync(user))
            {
                LimparConfiguracaoMfa();

                return RedirectToAction(nameof(Index));
            }

            // ==========================================
            // VALIDAR CONFIGURAÇÃO PENDENTE
            // ==========================================

            var chaveAtual =
                await _userManager.GetAuthenticatorKeyAsync(user);

            if (string.IsNullOrWhiteSpace(chaveAtual))
            {
                LimparConfiguracaoMfa();

                return Falha(
                    "Configure o autenticador antes de ativá-lo.");
            }

            var erroConfiguracao =
                await ValidarConfiguracaoPendenteAsync(
                    user,
                    chaveAtual);

            if (erroConfiguracao != null)
            {
                LimparConfiguracaoMfa();

                return Falha(erroConfiguracao);
            }

            // ==========================================
            // CONFIRMAR SENHA ATUAL
            // ==========================================

            if (!await ValidarSenhaAsync(user, senha))
            {
                return Falha(
                    "Não foi possível validar sua senha.");
            }

            // Verifica novamente a configuração caso
            // a validação da senha tenha alterado o Stamp.
            erroConfiguracao =
                await ValidarConfiguracaoPendenteAsync(
                    user,
                    chaveAtual);

            if (erroConfiguracao != null)
            {
                LimparConfiguracaoMfa();

                return Falha(erroConfiguracao);
            }

            // ==========================================
            // NORMALIZAR CÓDIGO DO AUTENTICADOR
            // ==========================================

            var codigoNormalizado =
                NormalizarCodigo(codigo);

            if (!FormatoCodigoValido(codigoNormalizado))
            {
                return ExibirConfiguracaoMfa(
                    user,
                    chaveAtual,
                    "Informe um código válido de seis dígitos.");
            }

            // ==========================================
            // VALIDAR CÓDIGO TOTP PELO IDENTITY
            // ==========================================

            var codigoValido =
                await _userManager.VerifyTwoFactorTokenAsync(
                    user,
                    _userManager.Options.Tokens
                        .AuthenticatorTokenProvider,
                    codigoNormalizado);


            if (!codigoValido)
            {
                var continuar =
                    await RegistrarFalhaMfaAsync(user);

                if (!continuar)
                {
                    return RedirectToAction(
                        "Login",
                        "Conta");
                }

                // Mantém a mesma chave durante a tentativa.
                // Não obriga o usuário a escanear outro QR Code.
                return ExibirConfiguracaoMfa(
                    user,
                    chaveAtual,
                    "Código inválido ou expirado. " +
                    "Confira o aplicativo autenticador.");
            }

            // ==========================================
            // ATIVAR MFA E GERAR CÓDIGOS
            // ==========================================

            string[] codigos;

            await using (var transaction =
                await _db.Database.BeginTransactionAsync())
            {
                var resultado =
                    await _userManager.SetTwoFactorEnabledAsync(
                        user,
                        true);

                if (!resultado.Succeeded)
                {
                    return Falha(
                        "Não foi possível ativar a autenticação.");
                }

                var recoveryCodes =
                    await _userManager
                        .GenerateNewTwoFactorRecoveryCodesAsync(
                            user,
                            QuantidadeCodigosRecuperacao);

                codigos = recoveryCodes?.ToArray()
                    ?? Array.Empty<string>();

                if (codigos.Length !=
                    QuantidadeCodigosRecuperacao)
                {
                    return Falha(
                        "Não foi possível gerar os códigos " +
                        "de recuperação.");
                }

                var resetResult =
                    await _userManager
                        .ResetAccessFailedCountAsync(user);

                if (!resetResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível concluir a ativação.");
                }

                var stampResult =
                    await _userManager
                        .UpdateSecurityStampAsync(user);

                if (!stampResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível atualizar " +
                        "a segurança da conta.");
                }

                await transaction.CommitAsync();
            }

            // ==========================================
            // ENCERRAR SESSÃO APÓS ATIVAÇÃO
            // ==========================================

            LimparConfiguracaoMfa();

            await _signInManager.ForgetTwoFactorClientAsync();

            await _signInManager.SignOutAsync();

            HttpContext.Session.Clear();

            Response.Headers["Referrer-Policy"] =
                "no-referrer";

            Response.Headers["Cache-Control"] =
                "no-store";

            ViewData["CodigosRenovados"] = false;

            // Exibe os códigos somente nesta resposta.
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
            Response.Headers["Referrer-Policy"] =
                "no-referrer";

            var user = await _signInManager
                .ValidateSecurityStampAsync(User);

            if (user == null)
            {
                return await EncerrarSessaoAsync();
            }

            // A renovação só é permitida com MFA ativo.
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

            var codigoNormalizado =
                NormalizarCodigo(codigo);

            if (!FormatoCodigoValido(codigoNormalizado))
            {
                return Falha(
                    "Informe um código válido de seis dígitos.");
            }

            // Confirma o autenticador atual.
            var codigoValido =
                await _userManager.VerifyTwoFactorTokenAsync(
                    user,
                    _userManager.Options.Tokens
                        .AuthenticatorTokenProvider,
                    codigoNormalizado);

            if (!codigoValido)
            {
                var continuar =
                    await RegistrarFalhaMfaAsync(user);

                if (!continuar)
                {
                    return RedirectToAction(
                        "Login",
                        "Conta");
                }

                return Falha(
                    "Código inválido ou expirado.");
            }

            // ==========================================
            // GERAR NOVOS CÓDIGOS
            // ==========================================

            string[] novosCodigos;

            await using (var transaction =
                await _db.Database.BeginTransactionAsync())
            {
                // A geração invalida os códigos anteriores.
                var recoveryCodes =
                    await _userManager
                        .GenerateNewTwoFactorRecoveryCodesAsync(
                            user,
                            QuantidadeCodigosRecuperacao);

                novosCodigos = recoveryCodes?.ToArray()
                    ?? Array.Empty<string>();

                if (novosCodigos.Length !=
                    QuantidadeCodigosRecuperacao)
                {
                    return Falha(
                        "Não foi possível gerar novos códigos.");
                }

                var resetResult =
                    await _userManager
                        .ResetAccessFailedCountAsync(user);

                if (!resetResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível concluir a operação.");
                }

                // Invalida as sessões anteriores.
                var stampResult =
                    await _userManager
                        .UpdateSecurityStampAsync(user);

                if (!stampResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível atualizar " +
                        "a segurança da conta.");
                }

                await transaction.CommitAsync();
            }

            LimparConfiguracaoMfa();

            await _signInManager.ForgetTwoFactorClientAsync();

            await _signInManager.SignOutAsync();

            HttpContext.Session.Clear();

            Response.Headers["Cache-Control"] =
                "no-store";

            ViewData["CodigosRenovados"] = true;


            return View(
                "CodigosRecuperacao",
                novosCodigos);
        }

        // ==========================================
        // VALIDAR CONFIGURAÇÃO PENDENTE
        // ==========================================

        private async Task<string?>
            ValidarConfiguracaoPendenteAsync(
                ApplicationUser user,
                string chaveAtual)
        {
            var usuarioConfiguracao =
                HttpContext.Session.GetInt32(
                    SessionUserId);

            var hashConfiguracao =
                HttpContext.Session.GetString(
                    SessionHash);

            var stampConfiguracao =
                HttpContext.Session.GetString(
                    SessionStamp);

            var expiracaoConfiguracao =
                HttpContext.Session.GetString(
                    SessionExpiracao);

            // Confirma o vínculo com o usuário atual.
            if (usuarioConfiguracao != user.Id ||
                string.IsNullOrWhiteSpace(hashConfiguracao) ||
                string.IsNullOrWhiteSpace(stampConfiguracao))
            {
                return
                    "Configuração não encontrada. " +
                    "Inicie uma nova configuração.";
            }

            // Confirma o Security Stamp.
            var stampAtual =
                await _userManager.GetSecurityStampAsync(user);

            if (!string.Equals(
                    stampConfiguracao,
                    stampAtual,
                    StringComparison.Ordinal))
            {
                return
                    "A sessão de segurança foi alterada. " +
                    "Entre novamente, se necessário, " +
                    "e configure o autenticador.";
            }

            // Confirma a validade da configuração.
            if (!long.TryParse(
                    expiracaoConfiguracao,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var expiracao))
            {
                return
                    "Configuração inválida. " +
                    "Inicie uma nova configuração.";
            }

            if (DateTimeOffset.UtcNow
                    .ToUnixTimeSeconds() >= expiracao)
            {
                return
                    "A configuração expirou. " +
                    "Configure novamente o autenticador.";
            }

            // Confirma que a chave não foi modificada.
            var hashAtual =
                GerarHashChave(chaveAtual);

            if (!string.Equals(
                    hashAtual,
                    hashConfiguracao,
                    StringComparison.Ordinal))
            {
                return
                    "A chave do autenticador foi alterada. " +
                    "Inicie uma nova configuração.";
            }

            return null;
        }

        // ==========================================
        // GERAR E EXIBIR QR CODE
        // ==========================================

        private IActionResult ExibirConfiguracaoMfa(
            ApplicationUser user,
            string chave,
            string? erro = null)
        {
            var conta =
                string.IsNullOrWhiteSpace(user.Email)
                    ? $"Conta-{user.Id}"
                    : user.Email;

            // URI compatível com aplicativos TOTP.
            var uri =
                $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:" +
                $"{Uri.EscapeDataString(conta)}" +
                $"?secret={Uri.EscapeDataString(chave)}" +
                $"&issuer={Uri.EscapeDataString(Issuer)}" +
                "&algorithm=SHA1" +
                "&digits=6" +
                "&period=30";

            using var generator =
                new global::QRCoder.QRCodeGenerator();

            using var qrData =
                generator.CreateQrCode(
                    uri,
                    global::QRCoder.QRCodeGenerator
                        .ECCLevel.M);

            using var qrCode =
                new global::QRCoder.PngByteQRCode(qrData);

            var imagem =
                Convert.ToBase64String(
                    qrCode.GetGraphic(8));

            Response.Headers["Referrer-Policy"] =
                "no-referrer";

            Response.Headers["Cache-Control"] =
                "no-store";

            ViewData["MfaErro"] = erro;

            var model = new ConfigurarMfaViewModel
            {
                Chave = chave,
                QrCodeBase64 = imagem
            };

            return View("Configurar", model);
        }

        // ==========================================
        // VALIDAR SENHA ATUAL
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

            // Garante que a proteção contra tentativas
            // inválidas esteja habilitada.
            if (!await _userManager.GetLockoutEnabledAsync(user))
            {
                var resultado =
                    await _userManager.SetLockoutEnabledAsync(
                        user,
                        true);

                if (!resultado.Succeeded)
                {
                    return false;
                }
            }

            if (await _userManager.IsLockedOutAsync(user))
            {
                await EncerrarSessaoAsync();

                return false;
            }

            var senhaValida =
                await _userManager.CheckPasswordAsync(
                    user,
                    senha);

            if (!senhaValida)
            {
                await RegistrarFalhaMfaAsync(user);

                return false;
            }

            // Não reinicia o contador aqui.
            // O autenticador ainda precisa ser validado.
            return true;
        }

        // ==========================================
        // REGISTRAR TENTATIVAS INVÁLIDAS
        // ==========================================

        private async Task<bool> RegistrarFalhaMfaAsync(
            ApplicationUser user)
        {
            var resultado =
                await _userManager.AccessFailedAsync(user);

            if (!resultado.Succeeded ||
                await _userManager.IsLockedOutAsync(user))
            {
                await EncerrarSessaoAsync();

                return false;
            }

            return true;
        }

        // ==========================================
        // NORMALIZAR CÓDIGO TOTP
        // ==========================================

        private static string NormalizarCodigo(
            string? codigo)
        {
            return (codigo ?? string.Empty)
                .Trim()
                .Replace(" ", "")
                .Replace("-", "");
        }

        private static bool FormatoCodigoValido(
            string codigo)
        {
            return codigo.Length == 6 &&
                   codigo.All(c => c >= '0' && c <= '9');
        }

        // ==========================================
        // GERAR HASH DA CHAVE
        // ==========================================

        private static string GerarHashChave(
            string chave)
        {
            return Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(chave)));
        }

        // ==========================================
        // LIMPAR CONFIGURAÇÃO PENDENTE
        // ==========================================

        private void LimparConfiguracaoMfa()
        {
            HttpContext.Session.Remove(
                SessionUserId);

            HttpContext.Session.Remove(
                SessionHash);

            HttpContext.Session.Remove(
                SessionStamp);

            HttpContext.Session.Remove(
                SessionExpiracao);

            // Remove o diagnóstico da implementação antiga.
            HttpContext.Session.Remove(
                "Mfa:DiagnosticoChave");
        }

        // ==========================================
        // ENCERRAR SESSÃO
        // ==========================================

        private async Task<IActionResult>
            EncerrarSessaoAsync()
        {
            LimparConfiguracaoMfa();

            await _signInManager
                .ForgetTwoFactorClientAsync();

            await _signInManager.SignOutAsync();

            HttpContext.Session.Clear();

            return RedirectToAction(
                "Login",
                "Conta");
        }

        // ==========================================
        // TRATAMENTO DE FALHAS
        // ==========================================

        private IActionResult Falha(
            string mensagem)
        {
            TempData["MfaErro"] = mensagem;

            return RedirectToAction(nameof(Index));
        }
    }
}
