using Microsoft.AspNetCore.Identity;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Utils;

namespace WebApplicationPods.Middlewares
{
    public sealed class EntregadorAtivoMiddleware
    {
        private readonly RequestDelegate _next;

        public EntregadorAtivoMiddleware(
            RequestDelegate next)
        {
            _next = next;
        }

        public async Task InvokeAsync(
            HttpContext context,
            SignInManager<ApplicationUser> signInManager,
            UserManager<ApplicationUser> userManager,
            BancoContext db)
        {
            // ==========================================
            // IGNORAR OUTROS PERFIS
            // ==========================================

            if (context.User.Identity?.IsAuthenticated != true ||
                !context.User.IsInRole("Entregador"))
            {
                await _next(context);
                return;
            }

            // ==========================================
            // VALIDAR SESSÃO
            // ==========================================

            var usuario =
                await signInManager.ValidateSecurityStampAsync(
                    context.User);

            if (usuario != null &&
                !await userManager.IsLockedOutAsync(usuario) &&
                await signInManager.CanSignInAsync(usuario))
            {
                var roles =
                    await userManager.GetRolesAsync(usuario);

                var perfilValido =
                    roles.Count == 1 &&
                    roles.Contains(
                        "Entregador",
                        StringComparer.OrdinalIgnoreCase);

                if (perfilValido &&
                    await EntregadorAcesso.EstaAtivoAsync(
                        db,
                        usuario,
                        context.RequestAborted))
                {
                    await _next(context);
                    return;
                }
            }

            // ==========================================
            // ENCERRAR SESSÃO INVÁLIDA
            // ==========================================

            await signInManager.ForgetTwoFactorClientAsync();

            await signInManager.SignOutAsync();

            context.Session.Clear();

            context.Response.Headers["Cache-Control"] =
                "no-store";

            // ==========================================
            // IDENTIFICAR REQUISIÇÕES HTML
            // ==========================================

            var requisicaoHtml =
                HttpMethods.IsGet(context.Request.Method) &&

                !context.Request.Path.StartsWithSegments(
                    "/api") &&

                !context.Request.Path.StartsWithSegments(
                    "/hubs") &&

                !string.Equals(
                    context.Request.Headers["X-Requested-With"]
                        .ToString(),
                    "XMLHttpRequest",
                    StringComparison.OrdinalIgnoreCase) &&

                context.Request.Headers.Accept
                    .ToString()
                    .Contains(
                        "text/html",
                        StringComparison.OrdinalIgnoreCase);

            if (requisicaoHtml)
            {
                var loginUrl =
                    context.Request.PathBase.Add(
                        new PathString("/Conta/Login"));

                context.Response.Redirect(
                    loginUrl.Value!);
            }
            else
            {
                context.Response.StatusCode =
                    StatusCodes.Status401Unauthorized;
            }
        }
    }
}
