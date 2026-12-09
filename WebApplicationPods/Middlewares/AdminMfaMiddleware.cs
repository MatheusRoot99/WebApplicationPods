using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Controllers;
using WebApplicationPods.Controllers;
using WebApplicationPods.Models;

namespace WebApplicationPods.Middlewares
{
    public sealed class AdminMfaMiddleware
    {
        private readonly RequestDelegate _next;

        private readonly ILogger<AdminMfaMiddleware> _logger;

        public AdminMfaMiddleware(
            RequestDelegate next,
            ILogger<AdminMfaMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(
            HttpContext context,
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager)
        {
            // Aplica a exigência somente aos administradores.
            if (context.User.Identity?.IsAuthenticated != true ||
                !context.User.IsInRole("Admin"))
            {
                await _next(context);
                return;
            }

            // Permite que o administrador encerre a sessão.
            if (IsLogout(context))
            {
                await _next(context);
                return;
            }

            // Verifica a validade da sessão diretamente no banco.
            var user = await signInManager
                .ValidateSecurityStampAsync(context.User);

            if (user == null)
            {
                await EncerrarSessaoAsync(
                    context,
                    signInManager);

                return;
            }

            // Confirma se o usuário continua sendo administrador.
            if (!await userManager.IsInRoleAsync(user, "Admin") ||
                await userManager.IsLockedOutAsync(user) ||
                !await signInManager.CanSignInAsync(user))
            {
                await EncerrarSessaoAsync(
                    context,
                    signInManager);

                return;
            }

            var mfaAtivado = await userManager
                .GetTwoFactorEnabledAsync(user);

            // ==========================================
            // ADMINISTRADOR AINDA NÃO CONFIGUROU O MFA
            // ==========================================

            if (!mfaAtivado)
            {
                // Permite somente as operações necessárias
                // para configurar o autenticador.
                if (IsConfiguracaoMfa(context))
                {
                    await _next(context);
                    return;
                }

                _logger.LogWarning(
                    "Acesso administrativo bloqueado: " +
                    "MFA não configurado. UserId: {UserId}",
                    user.Id);

                BloquearOuRedirecionar(
                    context,
                    "/Conta/Mfa",
                    StatusCodes.Status403Forbidden);

                return;
            }

            // ==========================================
            // VALIDAR CONFIGURAÇÃO DO AUTENTICADOR
            // ==========================================

            var chave = await userManager
                .GetAuthenticatorKeyAsync(user);

            if (string.IsNullOrWhiteSpace(chave))
            {
                _logger.LogWarning(
                    "Configuração MFA inconsistente. " +
                    "UserId: {UserId}",
                    user.Id);

                await EncerrarSessaoAsync(
                    context,
                    signInManager);

                return;
            }

            // ==========================================
            // CONFIRMAR O MFA NA SESSÃO ATUAL
            // ==========================================

            var sessaoComMfa = context.User
                .HasClaim("amr", "mfa");

            if (!sessaoComMfa)
            {
                _logger.LogWarning(
                    "Sessão administrativa sem segundo fator. " +
                    "UserId: {UserId}",
                    user.Id);

                await EncerrarSessaoAsync(
                    context,
                    signInManager);

                return;
            }

            // Administrador autenticado corretamente.
            await _next(context);
        }

        // ==========================================
        // ENDPOINTS PERMITIDOS PARA CONFIGURAÇÃO
        // ==========================================

        private static bool IsConfiguracaoMfa(
            HttpContext context)
        {
            var action = context.GetEndpoint()?
                .Metadata.GetMetadata<ControllerActionDescriptor>();

            if (action == null ||
                action.ControllerTypeInfo.AsType() !=
                    typeof(ContaMfaController))
            {
                return false;
            }

            var nomeMetodo = action.MethodInfo.Name;

            if (HttpMethods.IsGet(context.Request.Method))
            {
                return nomeMetodo ==
                    nameof(ContaMfaController.Index);
            }

            if (HttpMethods.IsPost(context.Request.Method))
            {
                return nomeMetodo ==
                           nameof(ContaMfaController.Configurar) ||
                       nomeMetodo ==
                           nameof(ContaMfaController.Ativar);
            }

            return false;
        }

        private static bool IsLogout(HttpContext context)
        {
            var action = context.GetEndpoint()?
                .Metadata.GetMetadata<ControllerActionDescriptor>();

            return action != null &&
                   action.ControllerTypeInfo.AsType() ==
                       typeof(ContaController) &&
                   action.MethodInfo.Name ==
                       nameof(ContaController.Logout) &&
                   HttpMethods.IsPost(context.Request.Method);
        }

        // ==========================================
        // ENCERRAMENTO DA SESSÃO
        // ==========================================

        private static async Task EncerrarSessaoAsync(
            HttpContext context,
            SignInManager<ApplicationUser> signInManager)
        {
            await signInManager.ForgetTwoFactorClientAsync();

            await signInManager.SignOutAsync();

            context.Session.Clear();

            BloquearOuRedirecionar(
                context,
                "/Conta/Login",
                StatusCodes.Status401Unauthorized);
        }

        // ==========================================
        // REDIRECIONAMENTO OU BLOQUEIO HTTP
        // ==========================================

        private static void BloquearOuRedirecionar(
            HttpContext context,
            string destino,
            int statusCode)
        {
            context.Response.Headers["Cache-Control"] =
                "no-store";

            if (IsNavegacaoHtml(context.Request))
            {
                var path = context.Request.PathBase.Add(
                    new PathString(destino));

                context.Response.Redirect(path.Value!);

                return;
            }

            // APIs e requisições AJAX não recebem
            // redirecionamentos para páginas HTML.
            context.Response.StatusCode = statusCode;
        }

        private static bool IsNavegacaoHtml(
            HttpRequest request)
        {
            if (!HttpMethods.IsGet(request.Method))
                return false;

            if (request.Path.StartsWithSegments("/api") ||
                request.Path.StartsWithSegments("/hubs"))
            {
                return false;
            }

            if (request.Headers.TryGetValue(
                    "X-Requested-With", out var value) &&
                string.Equals(
                    value.ToString(),
                    "XMLHttpRequest",
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return request.Headers.Accept.ToString()
                .Contains(
                    "text/html",
                    StringComparison.OrdinalIgnoreCase);
        }
    }
}