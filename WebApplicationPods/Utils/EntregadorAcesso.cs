using Microsoft.EntityFrameworkCore;
using WebApplicationPods.Data;
using WebApplicationPods.Models;

namespace WebApplicationPods.Utils
{
    public static class EntregadorAcesso
    {
        // ==========================================
        // VERIFICAR ENTREGADOR ATIVO
        // ==========================================

        public static async Task<bool> EstaAtivoAsync(
            BancoContext db,
            ApplicationUser usuario,
            CancellationToken cancellationToken = default)
        {
            if (usuario.LojaId is not int lojaId ||
                lojaId <= 0)
            {
                return false;
            }

            return await db.Entregadores
                .IgnoreQueryFilters()
                .AnyAsync(
                    e => e.UserId == usuario.Id &&
                         e.LojaId == lojaId &&
                         e.Ativo &&
                         db.Lojas.Any(
                             l => l.Id == lojaId && l.Ativa),
                    cancellationToken);
        }

        // ==========================================
        // VERIFICAR PERMISSÃO DE LOGIN
        // ==========================================

        public static Task<bool> PodeEntrarAsync(
            BancoContext db,
            ApplicationUser usuario,
            IList<string> roles,
            CancellationToken cancellationToken = default)
        {
            if (!roles.Contains(
                    "Entregador",
                    StringComparer.OrdinalIgnoreCase))
            {
                // Não interfere nos demais perfis.

                return Task.FromResult(true);
            }

            // Entregadores não devem acumular
            // outros perfis administrativos.

            if (roles.Count != 1)
            {
                return Task.FromResult(false);
            }

            return EstaAtivoAsync(
                db,
                usuario,
                cancellationToken);
        }
    }
}
