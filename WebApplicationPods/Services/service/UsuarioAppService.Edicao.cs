using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using WebApplicationPods.Models;
using WebApplicationPods.Utils;
using WebApplicationPods.ViewModels;
using Microsoft.Data.SqlClient;

namespace WebApplicationPods.Services
{
    public sealed partial class UsuarioAppService
    {
        // ==========================================
        // EDITAR LOJISTA
        // ==========================================

        public async Task<IdentityResult> EditarLojistaAsync(
            ClaimsPrincipal ator,
            LojistaEditViewModel vm,
            CancellationToken cancellationToken = default)
        {
            return await ExecutarEdicaoAsync(
                async () =>
                {
                    var operador =
                        await ObterOperadorValidoAsync(ator);

                    if (operador == null ||
                        !await EhAdminMasterAsync(ator, operador))
                    {
                        return ResultadoEdicaoFalha(
                            "AcessoNegado",
                            "Você não possui permissão para esta operação.");
                    }

                    if (vm.Id <= 0)
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Lojista não encontrado.");
                    }

                    var usuario =
                        await _userManager.FindByIdAsync(
                            vm.Id.ToString());

                    if (usuario == null ||
                        !await PossuiPerfilExclusivoAsync(
                            usuario, "Lojista"))
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Lojista não encontrado.");
                    }

                    var nome =
                        (vm.Nome ?? string.Empty).Trim();

                    var cpf =
                        ApenasDigitos(vm.CPF);

                    var telefone =
                        NormalizarTelefone(vm.PhoneNumber);

                    var email =
                        NormalizarEmailEdicao(vm.Email);

                    var validacao =
                        await ValidarDadosEdicaoAsync(
                            usuario.Id,
                            nome,
                            cpf,
                            telefone,
                            email,
                            emailObrigatorio: true,
                            cancellationToken: cancellationToken);

                    if (!validacao.Succeeded)
                    {
                        return validacao;
                    }

                    AplicarDadosUsuario(
                        usuario,
                        nome,
                        cpf,
                        telefone,
                        email);

                    var resultado =
                        await _userManager.UpdateAsync(usuario);

                    return resultado;
                },
                cancellationToken);
        }

        // ==========================================
        // EDITAR ENTREGADOR
        // ==========================================

        public async Task<IdentityResult> EditarEntregadorAsync(
            ClaimsPrincipal ator,
            int lojaId,
            EntregadorEditViewModel vm,
            CancellationToken cancellationToken = default)
        {
            bool? novoStatus = null;
            int? operadorId = null;
            var resultado = await ExecutarEdicaoAsync(
                async () =>
                {
                    // ==========================================
                    // VALIDAR OPERADOR
                    // ==========================================

                    var operador =
                        await ObterOperadorValidoAsync(ator);

                    if (operador == null ||
                        !await PodeGerenciarLojaAsync(
                            ator,
                            operador,
                            lojaId))
                    {
                        return ResultadoEdicaoFalha(
                            "AcessoNegado",
                            "Você não possui acesso a esta loja.");
                    }

                    operadorId = operador.Id;

                    var lojaValida =
                        await _db.Lojas.AnyAsync(
                            x => x.Id == lojaId &&
                                 x.Ativa,
                            cancellationToken);

                    if (!lojaValida)
                    {
                        return ResultadoEdicaoFalha(
                            "AcessoNegado",
                            "Loja inexistente ou inativa.");
                    }

                    // ==========================================
                    // LOCALIZAR ENTREGADOR DA LOJA
                    // ==========================================

                    var entregador =
                        await _db.Entregadores
                            .IgnoreQueryFilters()
                            .Include(x => x.Usuario)
                            .FirstOrDefaultAsync(
                                x => x.Id == vm.Id &&
                                     x.LojaId == lojaId,
                                cancellationToken);

                    if (entregador?.Usuario == null)
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Entregador não encontrado.");
                    }

                    var usuario = entregador.Usuario;

                    // O vínculo precisa ser consistente.
                    if (entregador.UserId != usuario.Id ||
                        usuario.LojaId != lojaId)
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Entregador não encontrado.");
                    }

                    // Impede editar contas administrativas
                    // ou contas que possuam outros perfis.
                    if (!await PossuiPerfilExclusivoAsync(
                            usuario,
                            "Entregador"))
                    {
                        return ResultadoEdicaoFalha(
                            "NaoEncontrado",
                            "Entregador não encontrado.");
                    }

                    // ==========================================
                    // NORMALIZAR DADOS
                    // ==========================================

                    var nome =
                        (vm.Nome ?? string.Empty).Trim();

                    var cpf =
                        ApenasDigitos(vm.CPF);

                    var telefone =
                        NormalizarTelefone(vm.PhoneNumber);

                    var email =
                        NormalizarEmailEdicao(vm.Email);

                    var veiculo =
                        vm.Veiculo?.Trim();

                    var placa =
                        vm.PlacaVeiculo?.Trim();

                    var observacoes =
                        vm.Observacoes?.Trim();

                    // ==========================================
                    // VALIDAR DADOS DO USUÁRIO
                    // ==========================================

                    var validacao =
                        await ValidarDadosEdicaoAsync(
                            usuario.Id,
                            nome,
                            cpf,
                            telefone,
                            email,
                            emailObrigatorio: false,
                            cancellationToken: cancellationToken);

                    if (!validacao.Succeeded)
                    {
                        return validacao;
                    }

                    // ==========================================
                    // VALIDAR DADOS DO ENTREGADOR
                    // ==========================================

                    var erros =
                        new List<IdentityError>();

                    if (veiculo?.Length > 80)
                    {
                        erros.Add(
                            CriarErro(
                                "Veiculo",
                                "O veículo deve possuir até 80 caracteres."));
                    }

                    if (placa?.Length > 20)
                    {
                        erros.Add(
                            CriarErro(
                                "PlacaVeiculo",
                                "A placa deve possuir até 20 caracteres."));
                    }

                    if (observacoes?.Length > 500)
                    {
                        erros.Add(
                            CriarErro(
                                "Observacoes",
                                "As observações devem possuir até 500 caracteres."));
                    }

                    if (erros.Count > 0)
                    {
                        return IdentityResult.Failed(
                            erros.ToArray());
                    }

                    // ==========================================
                    // ATUALIZAR CONTA IDENTITY
                    // ==========================================

                    var statusAlterado =
                        entregador.Ativo != vm.Ativo;
                    if (statusAlterado) novoStatus = vm.Ativo;

                    AplicarDadosUsuario(
                        usuario,
                        nome,
                        cpf,
                        telefone,
                        email,
                        statusAlterado);

                    var resultadoUsuario =
                        await _userManager.UpdateAsync(usuario);

                    if (!resultadoUsuario.Succeeded)
                    {
                        return resultadoUsuario;
                    }

                    // ==========================================
                    // ATUALIZAR REGISTRO DO ENTREGADOR
                    // ==========================================

                    entregador.Nome = nome;

                    entregador.Telefone = telefone;

                    entregador.Veiculo = veiculo;

                    entregador.PlacaVeiculo = placa;

                    entregador.Observacoes = observacoes;

                    entregador.Ativo = vm.Ativo;

                    // LojaId e UserId não podem ser modificados
                    // através da edição dos dados pessoais.

                    await _db.SaveChangesAsync(
                        cancellationToken);

                    return IdentityResult.Success;
                },
                cancellationToken);
            if (resultado.Succeeded && novoStatus.HasValue)
                _logger.LogInformation("Status do entregador alterado na edição. OperadorId: {OperadorId}, LojaId: {LojaId}, EntregadorId: {EntregadorId}, Ativo: {Ativo}",
                    operadorId, lojaId, vm.Id, novoStatus.Value);
            return resultado;
        }

        // ==========================================
        // VALIDAR OPERADOR AUTENTICADO
        // ==========================================

        private async Task<ApplicationUser?>
            ObterOperadorValidoAsync(
                ClaimsPrincipal ator)
        {
            if (ator.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var usuario =
                await _userManager.GetUserAsync(ator);

            if (usuario == null)
            {
                return null;
            }

            if (await _userManager.IsLockedOutAsync(usuario))
            {
                return null;
            }

            var tipoClaimStamp =
                _userManager.Options.ClaimsIdentity
                    .SecurityStampClaimType;

            var stampSessao =
                ator.FindFirst(tipoClaimStamp)?.Value;

            var stampAtual =
                await _userManager
                    .GetSecurityStampAsync(usuario);

            if (string.IsNullOrWhiteSpace(stampSessao) ||
                !string.Equals(
                    stampSessao,
                    stampAtual,
                    StringComparison.Ordinal))
            {
                return null;
            }

            return usuario;
        }

        // ==========================================
        // VALIDAR ADMINISTRADOR MASTER
        // ==========================================

        private async Task<bool> EhAdminMasterAsync(
            ClaimsPrincipal ator,
            ApplicationUser usuario)
        {
            if (usuario.LojaId.HasValue)
            {
                return false;
            }

            if (!ator.IsInRole("Admin"))
            {
                return false;
            }

            // Exige autenticação administrativa
            // com segundo fator validado.
            if (!ator.HasClaim("amr", "mfa"))
            {
                return false;
            }

            if (!await _userManager
                    .GetTwoFactorEnabledAsync(usuario))
            {
                return false;
            }

            return await _userManager.IsInRoleAsync(
                usuario,
                "Admin");
        }

        // ==========================================
        // VALIDAR ACESSO À LOJA
        // ==========================================

        private async Task<bool> PodeGerenciarLojaAsync(
            ClaimsPrincipal ator,
            ApplicationUser usuario,
            int lojaId)
        {
            if (lojaId <= 0)
            {
                return false;
            }

            if (ator.IsInRole("Admin"))
            {
                return await EhAdminMasterAsync(
                    ator,
                    usuario);
            }

            if (!ator.IsInRole("Lojista"))
            {
                return false;
            }

            if (!await _userManager.IsInRoleAsync(
                    usuario,
                    "Lojista"))
            {
                return false;
            }

            // O vínculo persistido no banco tem prioridade.
            return usuario.LojaId == lojaId;
        }

        // ==========================================
        // VALIDAR PERFIL EXCLUSIVO
        // ==========================================

        private async Task<bool>
            PossuiPerfilExclusivoAsync(
                ApplicationUser usuario,
                string perfil)
        {
            var roles =
                await _userManager.GetRolesAsync(usuario);

            return roles.Count == 1 &&
                   roles.Contains(
                       perfil,
                       StringComparer.OrdinalIgnoreCase);
        }

        // ==========================================
        // VALIDAR DADOS COMPARTILHADOS DA EDIÇÃO
        // ==========================================

        private async Task<IdentityResult>
            ValidarDadosEdicaoAsync(
                int usuarioId,
                string nome,
                string cpf,
                string telefone,
                string? email,
                bool emailObrigatorio,
                CancellationToken cancellationToken)
        {
            var erros =
                new List<IdentityError>();

            // ==========================================
            // VALIDAR NOME
            // ==========================================

            if (string.IsNullOrWhiteSpace(nome) ||
                nome.Length > 150)
            {
                erros.Add(
                    CriarErro(
                        "Nome",
                        "Informe um nome válido."));
            }

            // ==========================================
            // VALIDAR CPF
            // ==========================================

            if (!CpfValidator.EhCpfValido(cpf))
            {
                erros.Add(
                    CriarErro(
                        "CPF",
                        "Informe um CPF válido."));
            }

            // ==========================================
            // VALIDAR TELEFONE
            // ==========================================

            if (telefone.Length is not (10 or 11))
            {
                erros.Add(
                    CriarErro(
                        "PhoneNumber",
                        "Informe um telefone válido com DDD."));
            }

            // ==========================================
            // VALIDAR E-MAIL
            // ==========================================

            if (emailObrigatorio &&
                string.IsNullOrWhiteSpace(email))
            {
                erros.Add(
                    CriarErro(
                        "Email",
                        "Informe um e-mail."));
            }
            else if (email != null &&
                     (email.Length > 254 ||
                      !new EmailAddressAttribute().IsValid(email)))
            {
                erros.Add(
                    CriarErro(
                        "Email",
                        "Informe um e-mail válido."));
            }

            if (erros.Count > 0)
            {
                return IdentityResult.Failed(
                    erros.ToArray());
            }

            // ==========================================
            // VERIFICAR CPF DUPLICADO
            // ==========================================

            var cpfIndisponivel =
                await _userManager.Users.AnyAsync(
                    x => x.Id != usuarioId &&
                         (
                             x.CPF == cpf ||
                             x.PhoneNumber == cpf ||
                             x.PhoneNumber == "55" + cpf ||
                             x.PhoneNumber == "+55" + cpf
                         ),
                    cancellationToken);

            if (cpfIndisponivel)
            {
                erros.Add(
                    CriarErro(
                        "CPF",
                        "CPF indisponível ou associado a outra credencial."));
            }

            // ==========================================
            // VERIFICAR TELEFONE DUPLICADO
            // ==========================================

            var telefoneIndisponivel =
                await _userManager.Users.AnyAsync(
                    x => x.Id != usuarioId &&
                         (
                             x.CPF == telefone ||
                             x.PhoneNumber == telefone ||
                             x.PhoneNumber == "55" + telefone ||
                             x.PhoneNumber == "+55" + telefone
                         ),
                    cancellationToken);

            if (telefoneIndisponivel)
            {
                erros.Add(
                    CriarErro(
                        "PhoneNumber",
                        "Telefone indisponível ou associado a outra credencial."));
            }

            // ==========================================
            // VERIFICAR E-MAIL DUPLICADO
            // ==========================================

            if (email != null)
            {
                var emailNormalizado =
                    _userManager.NormalizeEmail(email);

                var emailIndisponivel =
                    await _userManager.Users.AnyAsync(
                        x => x.Id != usuarioId &&
                             x.NormalizedEmail ==
                                 emailNormalizado,
                        cancellationToken);

                if (emailIndisponivel)
                {
                    erros.Add(
                        CriarErro(
                            "Email",
                            "E-mail já cadastrado."));
                }
            }

            return erros.Count > 0
                ? IdentityResult.Failed(erros.ToArray())
                : IdentityResult.Success;
        }

        // ==========================================
        // APLICAR DADOS AO USUÁRIO
        // ==========================================

        private static void AplicarDadosUsuario(
            ApplicationUser usuario,
            string nome,
            string cpf,
            string telefone,
            string? email,
            bool invalidarSessao = false)
        {
            var cpfAlterado =
                !string.Equals(
                    usuario.CPF,
                    cpf,
                    StringComparison.Ordinal);

            var telefoneAlterado =
                !string.Equals(
                    usuario.PhoneNumber,
                    telefone,
                    StringComparison.Ordinal);

            var emailAlterado =
                !string.Equals(
                    usuario.Email,
                    email,
                    StringComparison.Ordinal);

            usuario.Nome = nome;

            usuario.CPF = cpf;

            if (cpfAlterado)
            {
                usuario.UserName = cpf;
            }

            usuario.PhoneNumber = telefone;

            if (telefoneAlterado)
            {
                usuario.PhoneNumberConfirmed = false;
            }

            if (emailAlterado)
            {
                usuario.Email = email;

                usuario.EmailConfirmed = false;
            }

            // Alterações sensíveis invalidam
            // as sessões anteriores do usuário.
            if (cpfAlterado ||
                telefoneAlterado ||
                emailAlterado ||
                invalidarSessao)
            {
                usuario.SecurityStamp =
                    Guid.NewGuid().ToString();
            }
        }

        // ==========================================
        // EXECUTAR EDIÇÃO TRANSACIONAL
        // ==========================================

        private async Task<IdentityResult> ExecutarEdicaoAsync(
    Func<Task<IdentityResult>> operacao,
    CancellationToken cancellationToken)
        {
            var confirmado = false;

            try
            {
                await using var transaction =
                    await _db.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable,
                        cancellationToken);

                var resultado =
                    await operacao();

                if (!resultado.Succeeded)
                {
                    // A transação será revertida ao ser descartada.
                    return resultado;
                }

                await transaction.CommitAsync(
                    cancellationToken);

                confirmado = true;

                return resultado;
            }
            catch (Exception ex) when (
                ex is DbUpdateException ||
                ex is SqlException
                {
                    Number: 1205 or 1222
                })
            {
                var sqlException =
                    ex as SqlException ??
                    ex.InnerException as SqlException;

                var numeroErro =
                    sqlException?.Number;

                _logger.LogWarning(
                    "Falha em operação transacional de usuário. " +
                    "Tipo: {ExceptionType}, SqlError: {SqlError}",
                    ex.GetType().Name,
                    numeroErro);

                // Violação de índice único.
                if (numeroErro is 2601 or 2627)
                {
                    return ResultadoEdicaoFalha(
                        "Cadastro",
                        "Uma das credenciais já está cadastrada " +
                        "ou foi utilizada em outra operação.");
                }

                // Deadlock ou tempo de espera por bloqueio.
                if (numeroErro is 1205 or 1222)
                {
                    return ResultadoEdicaoFalha(
                        "Cadastro",
                        "Outra operação está sendo realizada. " +
                        "Tente novamente.");
                }

                return ResultadoEdicaoFalha(
                    "Cadastro",
                    "Não foi possível concluir a operação. " +
                    "Verifique os dados e tente novamente.");
            }
            finally
            {
                if (!confirmado)
                {
                    _db.ChangeTracker.Clear();
                }
            }
        }


        // ==========================================
        // NORMALIZAR E-MAIL
        // ==========================================

        private static string? NormalizarEmailEdicao(
            string? email)
        {
            return string.IsNullOrWhiteSpace(email)
                ? null
                : email.Trim();
        }

        // ==========================================
        // RESULTADO PADRONIZADO DE FALHA
        // ==========================================

        private static IdentityResult ResultadoEdicaoFalha(
            string codigo,
            string mensagem)
        {
            return IdentityResult.Failed(
                CriarErro(codigo, mensagem));
        }
    }
}
