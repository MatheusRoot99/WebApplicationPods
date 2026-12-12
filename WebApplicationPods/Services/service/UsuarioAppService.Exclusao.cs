using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using WebApplicationPods.Models;

namespace WebApplicationPods.Services
{
    public sealed partial class UsuarioAppService
    {
        // ==========================================
        // EXCLUIR LOJISTA
        // ==========================================

        public async Task<IdentityResult> ExcluirLojistaAsync(
            ClaimsPrincipal ator,
            int usuarioId,
            CancellationToken cancellationToken = default)
        {
            int? operadorId = null;

            var resultado = await ExecutarEdicaoAsync(
                async () =>
                {
                    var operador =
                        await ObterOperadorValidoAsync(ator);

                    if (operador == null ||
                        !await EhAdminMasterAsync(ator, operador))
                    {
                        return ResultadoEdicaoFalha(
                            "AcessoNegado",
                            "Operação não autorizada.");
                    }

                    operadorId = operador.Id;

                    var usuario = usuarioId > 0
                        ? await _userManager.FindByIdAsync(
                            usuarioId.ToString())
                        : null;

                    if (usuario == null ||
                        usuario.Id == operador.Id ||
                        !await PossuiPerfilExclusivoAsync(
                            usuario, "Lojista"))
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Lojista não encontrado.");
                    }

                    // Preservar contas vinculadas a lojas,
                    // configurações financeiras e históricos.

                    if (usuario.LojaId.HasValue ||
                        await PossuiVinculosProtegidosAsync(
                            usuario.Id, cancellationToken) ||
                        await _db.Entregadores
                            .IgnoreQueryFilters()
                            .AnyAsync(
                                e => e.UserId == usuario.Id,
                                cancellationToken))
                    {
                        return ResultadoEdicaoFalha(
                            "Vinculo",
                            "A conta possui vínculos ou histórico " +
                            "e não pode ser excluída.");
                    }

                    return await _userManager.DeleteAsync(usuario);
                },
                cancellationToken);

            if (resultado.Succeeded)
            {
                _logger.LogInformation(
                    "Lojista excluído. " +
                    "OperadorId: {OperadorId}, " +
                    "UsuarioId: {UsuarioId}",
                    operadorId,
                    usuarioId);
            }

            return resultado;
        }

        // ==========================================
        // EXCLUIR ENTREGADOR
        // ==========================================

        public async Task<IdentityResult> ExcluirEntregadorAsync(
            ClaimsPrincipal ator,
            int lojaId,
            int entregadorId,
            CancellationToken cancellationToken = default)
        {
            int? operadorId = null;
            int? usuarioId = null;

            var resultado = await ExecutarEdicaoAsync(
                async () =>
                {
                    var operador =
                        await ObterOperadorValidoAsync(ator);

                    if (operador == null ||
                        !await PodeGerenciarLojaAtivaAsync(
                            ator,
                            operador,
                            lojaId,
                            cancellationToken))
                    {
                        return ResultadoEdicaoFalha(
                            "AcessoNegado",
                            "Operação não autorizada.");
                    }

                    operadorId = operador.Id;

                    var entregador =
                        await ObterEntregadorParaAlteracaoAsync(
                            lojaId,
                            entregadorId,
                            cancellationToken);

                    if (entregador?.Usuario == null ||
                        entregador.Usuario.Id == operador.Id)
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Entregador não encontrado.");
                    }

                    var usuario = entregador.Usuario;

                    usuarioId = usuario.Id;

                    // Não excluir entregadores com histórico.

                    var possuiPedidos =
                        await _db.Pedidos
                            .IgnoreQueryFilters()
                            .AnyAsync(
                                p => p.EntregadorId == entregador.Id,
                                cancellationToken);

                    var possuiEntregas =
                        await _db.Entregas
                            .IgnoreQueryFilters()
                            .AnyAsync(
                                e => e.EntregadorId == entregador.Id,
                                cancellationToken);

                    if (possuiPedidos ||
                        possuiEntregas ||
                        await PossuiVinculosProtegidosAsync(
                            usuario.Id,
                            cancellationToken))
                    {
                        return ResultadoEdicaoFalha(
                            "Vinculo",
                            "Este entregador possui vínculos " +
                            "ou histórico. Utilize a opção Inativar.");
                    }

                    // Remove o registro operacional.

                    _db.Entregadores.Remove(entregador);

                    await _db.SaveChangesAsync(
                        cancellationToken);

                    // Remove a conta do Identity.
                    // A transação será revertida caso falhe.

                    return await _userManager.DeleteAsync(usuario);
                },
                cancellationToken);

            if (resultado.Succeeded)
            {
                _logger.LogInformation(
                    "Entregador excluído. " +
                    "OperadorId: {OperadorId}, " +
                    "UsuarioId: {UsuarioId}, " +
                    "LojaId: {LojaId}, " +
                    "EntregadorId: {EntregadorId}",
                    operadorId,
                    usuarioId,
                    lojaId,
                    entregadorId);
            }

            return resultado;
        }

        // ==========================================
        // ATIVAR OU INATIVAR ENTREGADOR
        // ==========================================

        public async Task<IdentityResult>
            AlternarAtivoEntregadorAsync(
                ClaimsPrincipal ator,
                int lojaId,
                int entregadorId,
                CancellationToken cancellationToken = default)
        {
            int? operadorId = null;
            bool ativo = false;

            var resultado = await ExecutarEdicaoAsync(
                async () =>
                {
                    var operador =
                        await ObterOperadorValidoAsync(ator);

                    if (operador == null ||
                        !await PodeGerenciarLojaAtivaAsync(
                            ator,
                            operador,
                            lojaId,
                            cancellationToken))
                    {
                        return ResultadoEdicaoFalha(
                            "AcessoNegado",
                            "Operação não autorizada.");
                    }

                    operadorId = operador.Id;

                    var entregador =
                        await ObterEntregadorParaAlteracaoAsync(
                            lojaId,
                            entregadorId,
                            cancellationToken);

                    if (entregador?.Usuario == null ||
                        entregador.Usuario.Id == operador.Id)
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Entregador não encontrado.");
                    }

                    ativo = !entregador.Ativo;

                    entregador.Ativo = ativo;

                    // Invalidar sessões antigas.

                    var alteracao =
                        await _userManager.UpdateSecurityStampAsync(
                            entregador.Usuario);

                    if (!alteracao.Succeeded)
                    {
                        return alteracao;
                    }

                    await _db.SaveChangesAsync(
                        cancellationToken);

                    return IdentityResult.Success;
                },
                cancellationToken);

            if (resultado.Succeeded)
            {
                _logger.LogInformation(
                    "Status do entregador alterado. " +
                    "OperadorId: {OperadorId}, " +
                    "LojaId: {LojaId}, " +
                    "EntregadorId: {EntregadorId}, " +
                    "Ativo: {Ativo}",
                    operadorId,
                    lojaId,
                    entregadorId,
                    ativo);
            }

            return resultado;
        }

        // ==========================================
        // VALIDAR ACESSO À LOJA ATIVA
        // ==========================================

        private async Task<bool> PodeGerenciarLojaAtivaAsync(
            ClaimsPrincipal ator,
            ApplicationUser operador,
            int lojaId,
            CancellationToken cancellationToken)
        {
            return await PodeGerenciarLojaAsync(
                       ator,
                       operador,
                       lojaId) &&
                   await _db.Lojas.AnyAsync(
                       l => l.Id == lojaId && l.Ativa,
                       cancellationToken);
        }

        // ==========================================
        // LOCALIZAR ENTREGADOR AUTORIZADO
        // ==========================================

        private async Task<EntregadorModel?>
            ObterEntregadorParaAlteracaoAsync(
                int lojaId,
                int entregadorId,
                CancellationToken cancellationToken)
        {
            if (lojaId <= 0 || entregadorId <= 0)
            {
                return null;
            }

            var entregador =
                await _db.Entregadores
                    .IgnoreQueryFilters()
                    .Include(e => e.Usuario)
                    .SingleOrDefaultAsync(
                        e => e.Id == entregadorId &&
                             e.LojaId == lojaId,
                        cancellationToken);

            if (entregador?.Usuario == null)
            {
                return null;
            }

            if (entregador.UserId != entregador.Usuario.Id ||
                entregador.Usuario.LojaId != lojaId)
            {
                return null;
            }

            if (!await PossuiPerfilExclusivoAsync(
                    entregador.Usuario,
                    "Entregador"))
            {
                return null;
            }

            return entregador;
        }

        // ==========================================
        // VERIFICAR VÍNCULOS PROTEGIDOS
        // ==========================================

        private async Task<bool>
            PossuiVinculosProtegidosAsync(
                int usuarioId,
                CancellationToken cancellationToken)
        {
            var idTexto = usuarioId.ToString(
                System.Globalization.CultureInfo.InvariantCulture);

            var possuiLoja =
                await _db.Lojas
                    .IgnoreQueryFilters()
                    .AnyAsync(
                        l => l.DonoUserId == usuarioId,
                        cancellationToken);

            var possuiConfiguracao =
                await _db.LojaConfigs
                    .IgnoreQueryFilters()
                    .AnyAsync(
                        c => c.LojistaUserId == usuarioId,
                        cancellationToken);

            var possuiConfiguracaoFinanceira =
                await _db.MerchantPaymentConfigs
                    .IgnoreQueryFilters()
                    .AnyAsync(
                        c => c.UserId == usuarioId,
                        cancellationToken);

            var possuiHistorico =
                await _db.PedidoHistoricos
                    .IgnoreQueryFilters()
                    .AnyAsync(
                        h => h.UsuarioResponsavelId == idTexto,
                        cancellationToken);

            return possuiLoja ||
                   possuiConfiguracao ||
                   possuiConfiguracaoFinanceira ||
                   possuiHistorico;
        }
    }
}
