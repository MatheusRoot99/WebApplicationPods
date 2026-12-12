using Microsoft.AspNetCore.Identity;
using System.Security.Claims;

namespace WebApplicationPods.Services
{
    public sealed partial class UsuarioAppService
    {
        // ==========================================
        // REDEFINIR SENHA DE LOJISTA
        // ==========================================

        public async Task<IdentityResult>
            RedefinirSenhaLojistaAsync(
                ClaimsPrincipal ator,
                int usuarioId,
                string? novaSenha,
                CancellationToken cancellationToken = default)
        {
            int? operadorId = null;

            var resultado = await ExecutarEdicaoAsync(
                async () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // ==========================================
                    // VALIDAR OPERADOR AUTENTICADO
                    // ==========================================

                    var operador =
                        await ObterOperadorValidoAsync(ator);

                    if (operador == null ||
                        !await EhAdminMasterAsync(
                            ator,
                            operador))
                    {
                        _logger.LogWarning(
                            "Tentativa não autorizada de " +
                            "redefinição administrativa de senha.");

                        return ResultadoEdicaoFalha(
                            "AcessoNegado",
                            "Você não possui permissão " +
                            "para esta operação.");
                    }

                    operadorId = operador.Id;

                    // ==========================================
                    // VALIDAR USUÁRIO DE DESTINO
                    // ==========================================

                    if (usuarioId <= 0)
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Lojista não encontrado.");
                    }

                    // Impede utilizar este fluxo para
                    // redefinir a própria senha administrativa.

                    if (operador.Id == usuarioId)
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Lojista não encontrado.");
                    }

                    var usuario =
                        await _userManager.FindByIdAsync(
                            usuarioId.ToString());

                    if (usuario == null ||
                        !await PossuiPerfilExclusivoAsync(
                            usuario,
                            "Lojista"))
                    {
                        _logger.LogWarning(
                            "Redefinição administrativa recusada. " +
                            "OperadorId: {OperadorId}, " +
                            "UsuarioId: {UsuarioId}",
                            operador.Id,
                            usuarioId);

                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Lojista não encontrado.");
                    }

                    // ==========================================
                    // VALIDAR NOVA SENHA
                    // ==========================================

                    var tamanhoMinimo =
                        _userManager.Options.Password
                            .RequiredLength;

                    if (string.IsNullOrWhiteSpace(novaSenha) ||
                        novaSenha.Length < tamanhoMinimo ||
                        novaSenha.Length > 1024)
                    {
                        return ResultadoEdicaoFalha(
                            "Password",
                            $"A senha deve possuir pelo menos " +
                            $"{tamanhoMinimo} caracteres " +
                            "e no máximo 1024.");
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    // ==========================================
                    // GERAR TOKEN DE REDEFINIÇÃO
                    // ==========================================

                    // O token é utilizado exclusivamente
                    // no servidor e nunca retornado ao navegador.

                    var token =
                        await _userManager
                            .GeneratePasswordResetTokenAsync(
                                usuario);

                    // ==========================================
                    // REDEFINIR SENHA PELO IDENTITY
                    // ==========================================

                    var resultadoSenha =
                        await _userManager.ResetPasswordAsync(
                            usuario,
                            token,
                            novaSenha);

                    if (!resultadoSenha.Succeeded)
                    {
                        return resultadoSenha;
                    }

                    // ResetPasswordAsync atualiza o
                    // Security Stamp automaticamente.
                    //
                    // Não remover:
                    // - Autenticador MFA;
                    // - Códigos de recuperação;
                    // - Confirmação de e-mail;
                    // - Confirmação de telefone;
                    // - Vínculo com a loja;
                    // - Perfil do usuário.
                    //
                    // Também não desbloquear automaticamente
                    // contas que estejam em Lockout.

                    return IdentityResult.Success;
                },
                cancellationToken);

            // ==========================================
            // AUDITORIA APÓS CONFIRMAÇÃO DA TRANSAÇÃO
            // ==========================================

            if (resultado.Succeeded)
            {
                _logger.LogInformation(
                    "Senha de lojista redefinida " +
                    "administrativamente. " +
                    "OperadorId: {OperadorId}, " +
                    "UsuarioId: {UsuarioId}",
                    operadorId,
                    usuarioId);
            }
            else if (operadorId.HasValue)
            {
                _logger.LogWarning(
                    "Falha na redefinição de senha de lojista. " +
                    "OperadorId: {OperadorId}, " +
                    "UsuarioId: {UsuarioId}, " +
                    "Codigos: {Codigos}",
                    operadorId,
                    usuarioId,
                    string.Join(
                        ",",
                        resultado.Errors.Select(x => x.Code)));
            }

            return resultado;
        }
    }
}
