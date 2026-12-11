using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;
using WebApplicationPods.Utils;

namespace WebApplicationPods.Services
{
    public sealed class UsuarioAppService : IUsuarioAppService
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

        public async Task<IdentityResult> CriarAsync(
            string nome,
            string cpf,
            string telefone,
            string? email,
            string senha,
            string? perfil,
            CancellationToken cancellationToken = default)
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

            // ==========================================
            // VALIDAR PERFIL
            // ==========================================

            // Entregadores serão tratados em um fluxo próprio,
            // pois precisam estar vinculados a uma loja.

            if (perfil is not ("Admin" or "Lojista" or "Cliente"))
            {
                return IdentityResult.Failed(
                    CriarErro(
                        "Role",
                        "Selecione um perfil válido."));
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

            if (string.IsNullOrWhiteSpace(senha) ||
                senha.Length <
                    _userManager.Options.Password.RequiredLength ||
                senha.Length > 1024)
            {
                erros.Add(
                    CriarErro(
                        "Password",
                        $"A senha deve possuir pelo menos " +
                        $"{_userManager.Options.Password.RequiredLength} " +
                        "caracteres e no máximo 1024."));
            }

            if (erros.Count > 0)
            {
                return IdentityResult.Failed(erros.ToArray());
            }

            // ==========================================
            // VERIFICAR CREDENCIAIS DUPLICADAS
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

            if (email != null)
            {
                var emailNormalizado =
                    _userManager.NormalizeEmail(email);

                var emailIndisponivel =
                    await _userManager.Users.AnyAsync(
                        u => u.NormalizedEmail == emailNormalizado,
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
                return IdentityResult.Failed(erros.ToArray());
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

                LojaId = null
            };

            // ==========================================
            // CADASTRO TRANSACIONAL
            // ==========================================

            await using var transaction =
                await _db.Database.BeginTransactionAsync(
                    cancellationToken);

            try
            {
                var resultadoCadastro =
                    await _userManager.CreateAsync(
                        usuario,
                        senha);

                if (!resultadoCadastro.Succeeded)
                {
                    await transaction.RollbackAsync();

                    return resultadoCadastro;
                }

                // A criação da conta e a atribuição
                // do perfil precisam ocorrer juntas.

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

                await transaction.CommitAsync(
                    cancellationToken);

                _logger.LogInformation(
                    "Usuário criado com sucesso. " +
                    "UserId: {UserId}, Perfil: {Perfil}",
                    usuario.Id,
                    perfil);

                return IdentityResult.Success;
            }
            catch (DbUpdateException ex)
            {
                await transaction.RollbackAsync();

                _logger.LogWarning(
                    "Falha ao cadastrar usuário. " +
                    "Tipo: {ExceptionType}",
                    ex.GetType().Name);

                return IdentityResult.Failed(
                    CriarErro(
                        "Cadastro",
                        "Não foi possível salvar o usuário. " +
                        "Verifique os dados informados."));
            }
        }

        // ==========================================
        // MÉTODOS AUXILIARES
        // ==========================================

        private static string ApenasDigitos(string? valor)
        {
            return new string(
                (valor ?? string.Empty)
                    .Where(c => c >= '0' && c <= '9')
                    .ToArray());
        }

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
