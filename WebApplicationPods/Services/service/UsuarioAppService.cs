using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.Utils;

namespace WebApplicationPods.Services
{
    public sealed partial class UsuarioAppService : IUsuarioAppService
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly RoleManager<IdentityRole<int>> _roleManager;
        private readonly BancoContext _db;
        private readonly ILogger<UsuarioAppService> _logger;

        public UsuarioAppService(
            UserManager<ApplicationUser> userManager,
            RoleManager<IdentityRole<int>> roleManager,
            BancoContext db,
            ILogger<UsuarioAppService> logger)
        {
            _userManager = userManager;
            _roleManager = roleManager;
            _db = db;
            _logger = logger;
        }

        // ==========================================
        // CADASTRO DE USUÁRIOS
        // ==========================================

        public Task<IdentityResult> CriarAsync(
            string nome,
            string cpf,
            string telefone,
            string? email,
            string senha,
            string? perfil,
            CancellationToken cancellationToken = default)
        {
            return CriarInternoAsync(
                nome,
                cpf,
                telefone,
                email,
                senha,
                perfil,
                null,
                null,
                cancellationToken);
        }

        // ==========================================
        // CADASTRO DE ENTREGADORES
        // ==========================================

        public Task<IdentityResult> CriarEntregadorAsync(
            int lojaId,
            EntregadorCreateViewModel vm,
            CancellationToken cancellationToken = default)
        {
            if (lojaId <= 0)
            {
                return Task.FromResult(
                    IdentityResult.Failed(
                        CriarErro(
                            "Loja",
                            "Loja inválida.")));
            }

            return CriarInternoAsync(
                vm.Nome,
                vm.CPF,
                vm.PhoneNumber,
                vm.Email,
                vm.Password,
                "Entregador",
                lojaId,
                vm,
                cancellationToken);
        }

        // ==========================================
        // CADASTRO INTERNO COMPARTILHADO
        // ==========================================

        private async Task<IdentityResult> CriarInternoAsync(
            string nome,
            string cpf,
            string telefone,
            string? email,
            string senha,
            string? perfil,
            int? lojaId,
            EntregadorCreateViewModel? dadosEntregador,
            CancellationToken cancellationToken)
        {
            // ==========================================
            // NORMALIZAR OS DADOS
            // ==========================================

            nome = (nome ?? string.Empty).Trim();

            cpf = ApenasDigitos(cpf);

            telefone = NormalizarTelefone(telefone);

            email = string.IsNullOrWhiteSpace(email)
                ? null
                : email.Trim();

            var erros = new List<IdentityError>();

            var cadastroEntregador =
                dadosEntregador != null;

            // ==========================================
            // VALIDAR PERFIL
            // ==========================================

            if (string.IsNullOrWhiteSpace(perfil))
            {
                return IdentityResult.Failed(
                    CriarErro(
                        "Role",
                        "Selecione um perfil válido."));
            }

            if (cadastroEntregador)
            {
                // Entregadores precisam possuir
                // um vínculo obrigatório com uma loja.

                if (perfil != "Entregador" ||
                    !lojaId.HasValue ||
                    lojaId.Value <= 0)
                {
                    return IdentityResult.Failed(
                        CriarErro(
                            "Role",
                            "Cadastro de entregador inválido."));
                }

                // Validar informações específicas
                // do cadastro de entregadores.

                if (dadosEntregador!.Veiculo?.Length > 80 ||
                    dadosEntregador.PlacaVeiculo?.Length > 20 ||
                    dadosEntregador.Observacoes?.Length > 500)
                {
                    return IdentityResult.Failed(
                        CriarErro(
                            "Cadastro",
                            "Os dados do entregador excedem " +
                            "os limites permitidos."));
                }
            }
            else
            {
                // Perfis permitidos no cadastro
                // administrativo convencional.

                if (perfil is not
                    ("Admin" or "Lojista" or "Cliente") ||
                    lojaId.HasValue)
                {
                    return IdentityResult.Failed(
                        CriarErro(
                            "Role",
                            "Selecione um perfil válido."));
                }
            }

            if (!await _roleManager.RoleExistsAsync(perfil))
            {
                return IdentityResult.Failed(
                    CriarErro(
                        "Role",
                        "O perfil informado não está disponível."));
            }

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

            if (email != null &&
                (email.Length > 254 ||
                 !new EmailAddressAttribute().IsValid(email)))
            {
                erros.Add(
                    CriarErro(
                        "Email",
                        "Informe um e-mail válido."));
            }

            // ==========================================
            // VALIDAR SENHA
            // ==========================================

            var tamanhoMinimoSenha =
                _userManager.Options.Password.RequiredLength;

            if (string.IsNullOrWhiteSpace(senha) ||
                senha.Length < tamanhoMinimoSenha ||
                senha.Length > 1024)
            {
                erros.Add(
                    CriarErro(
                        "Password",
                        $"A senha deve possuir pelo menos " +
                        $"{tamanhoMinimoSenha} caracteres " +
                        "e no máximo 1024."));
            }

            // Interromper caso existam dados inválidos.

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
                    u => u.CPF == cpf ||
                         u.PhoneNumber == cpf ||
                         u.PhoneNumber == "55" + cpf ||
                         u.PhoneNumber == "+55" + cpf,
                    cancellationToken);

            if (cpfIndisponivel)
            {
                erros.Add(
                    CriarErro(
                        "CPF",
                        "CPF indisponível ou já associado " +
                        "a outra credencial."));
            }

            // ==========================================
            // VERIFICAR TELEFONE DUPLICADO
            // ==========================================

            var telefoneIndisponivel =
                await _userManager.Users.AnyAsync(
                    u => u.PhoneNumber == telefone ||
                         u.CPF == telefone ||
                         u.PhoneNumber == "55" + telefone ||
                         u.PhoneNumber == "+55" + telefone,
                    cancellationToken);

            if (telefoneIndisponivel)
            {
                erros.Add(
                    CriarErro(
                        "PhoneNumber",
                        "Telefone indisponível ou já associado " +
                        "a outra credencial."));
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
                        u => u.NormalizedEmail ==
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

            if (erros.Count > 0)
            {
                return IdentityResult.Failed(
                    erros.ToArray());
            }

            // ==========================================
            // PREPARAR USUÁRIO
            // ==========================================

            var usuario = new ApplicationUser
            {
                UserName = cpf,

                Nome = nome,

                CPF = cpf,

                PhoneNumber = telefone,

                Email = email,

                EmailConfirmed = false,

                PhoneNumberConfirmed = false,

                LockoutEnabled = true,

                TwoFactorEnabled = false,

                // Entregadores recebem a loja autorizada.
                // Demais usuários permanecem sem vínculo
                // neste fluxo de cadastro.

                LojaId = lojaId
            };

            // ==========================================
            // CADASTRO TRANSACIONAL
            // ==========================================

            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    cancellationToken);

            try
            {
                // ==========================================
                // VALIDAR LOJA DO ENTREGADOR
                // ==========================================

                if (cadastroEntregador)
                {
                    var lojaValida =
                        await _db.Lojas.AnyAsync(
                            x => x.Id == lojaId &&
                                 x.Ativa,
                            cancellationToken);

                    if (!lojaValida)
                    {
                        return IdentityResult.Failed(
                            CriarErro(
                                "Loja",
                                "Loja inexistente ou inativa."));
                    }
                }

                // ==========================================
                // CRIAR CONTA NO IDENTITY
                // ==========================================

                var resultadoCadastro =
                    await _userManager.CreateAsync(
                        usuario,
                        senha);

                if (!resultadoCadastro.Succeeded)
                {
                    await transaction.RollbackAsync();

                    return resultadoCadastro;
                }

                // ==========================================
                // ATRIBUIR PERFIL AO USUÁRIO
                // ==========================================

                var resultadoPerfil =
                    await _userManager.AddToRoleAsync(
                        usuario,
                        perfil);

                if (!resultadoPerfil.Succeeded)
                {
                    await transaction.RollbackAsync();

                    _logger.LogWarning(
                        "Falha na atribuição do perfil {Perfil}.",
                        perfil);

                    return IdentityResult.Failed(
                        CriarErro(
                            "Cadastro",
                            "Não foi possível atribuir o perfil. " +
                            "Nenhuma conta foi criada."));
                }

                // ==========================================
                // REGISTRAR O ENTREGADOR NA LOJA
                // ==========================================

                if (dadosEntregador != null)
                {
                    var entregador = new EntregadorModel
                    {
                        LojaId = lojaId!.Value,

                        UserId = usuario.Id,

                        Nome = usuario.Nome,

                        Telefone = telefone,

                        Veiculo =
                            dadosEntregador.Veiculo?.Trim(),

                        PlacaVeiculo =
                            dadosEntregador.PlacaVeiculo?.Trim(),

                        Observacoes =
                            dadosEntregador.Observacoes?.Trim(),

                        Ativo = dadosEntregador.Ativo,

                        DataCadastro = DateTime.Now
                    };

                    _db.Entregadores.Add(entregador);

                    await _db.SaveChangesAsync(
                        cancellationToken);
                }

                // ==========================================
                // CONFIRMAR TODAS AS ALTERAÇÕES
                // ==========================================

                await transaction.CommitAsync(
                    cancellationToken);

                _logger.LogInformation(
                    "Usuário criado com sucesso. " +
                    "UserId: {UserId}, " +
                    "Perfil: {Perfil}, " +
                    "LojaId: {LojaId}",
                    usuario.Id,
                    perfil,
                    lojaId);

                return IdentityResult.Success;
            }
            catch (DbUpdateException ex)
            {
                // Reverter todas as alterações caso
                // alguma gravação no banco falhe.

                await transaction.RollbackAsync();

                _logger.LogWarning(
                    "Falha ao cadastrar usuário. " +
                    "Perfil: {Perfil}, " +
                    "LojaId: {LojaId}, " +
                    "Tipo: {ExceptionType}",
                    perfil,
                    lojaId,
                    ex.GetType().Name);

                return IdentityResult.Failed(
                    CriarErro(
                        "Cadastro",
                        "Não foi possível salvar o usuário. " +
                        "Verifique os dados informados."));
            }
        }

        // ==========================================
        // REMOVER CARACTERES NÃO NUMÉRICOS
        // ==========================================

        private static string ApenasDigitos(string? valor)
        {
            return new string(
                (valor ?? string.Empty)
                    .Where(c => c >= '0' && c <= '9')
                    .ToArray());
        }

        // ==========================================
        // NORMALIZAR TELEFONE
        // ==========================================

        private static string NormalizarTelefone(
            string? telefone)
        {
            var digitos = ApenasDigitos(telefone);

            // Remove o DDI brasileiro quando informado.

            if ((digitos.Length is 12 or 13) &&
                digitos.StartsWith(
                    "55",
                    StringComparison.Ordinal))
            {
                digitos = digitos[2..];
            }

            return digitos;
        }

        // ==========================================
        // CRIAR ERRO PADRONIZADO
        // ==========================================

        private static IdentityError CriarErro(
            string codigo,
            string descricao)
        {
            return new IdentityError
            {
                Code = codigo,
                Description = descricao
            };
        }
    }
}
