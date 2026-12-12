using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Services.Interface;

namespace WebApplicationPods.Services
{
    public sealed partial class UsuarioAppService
        : IUsuarioAppService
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
            nome = (nome ?? string.Empty).Trim();

            cpf = ApenasDigitos(cpf);

            telefone = NormalizarTelefone(telefone);

            email = NormalizarEmailEdicao(email);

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
                if (perfil != "Entregador" ||
                    !lojaId.HasValue ||
                    lojaId.Value <= 0)
                {
                    return IdentityResult.Failed(
                        CriarErro(
                            "Role",
                            "Cadastro de entregador inválido."));
                }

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

            // ==========================================
            // VALIDAR SENHA
            // ==========================================

            var tamanhoMinimo =
                _userManager.Options.Password.RequiredLength;

            if (string.IsNullOrWhiteSpace(senha) ||
                senha.Length < tamanhoMinimo ||
                senha.Length > 1024)
            {
                return IdentityResult.Failed(
                    CriarErro(
                        "Password",
                        $"A senha deve possuir pelo menos " +
                        $"{tamanhoMinimo} caracteres " +
                        "e no máximo 1024."));
            }

            int? usuarioCriadoId = null;

            // ==========================================
            // CADASTRO TRANSACIONAL
            // ==========================================

            var resultado = await ExecutarEdicaoAsync(
                async () =>
                {
                    cancellationToken
                        .ThrowIfCancellationRequested();

                    // ======================================
                    // VALIDAR EXISTÊNCIA DO PERFIL
                    // ======================================

                    if (!await _roleManager
                            .RoleExistsAsync(perfil))
                    {
                        return IdentityResult.Failed(
                            CriarErro(
                                "Role",
                                "O perfil informado não está disponível."));
                    }

                    // ======================================
                    // VALIDAR DADOS E DUPLICIDADES
                    // ======================================

                    // ID zero indica um novo usuário.
                    // Nenhum usuário existente será ignorado.

                    var validacao =
                        await ValidarDadosEdicaoAsync(
                            usuarioId: 0,
                            nome: nome,
                            cpf: cpf,
                            telefone: telefone,
                            email: email,
                            emailObrigatorio:
                                perfil is "Admin" or "Lojista",
                            cancellationToken:
                                cancellationToken);

                    if (!validacao.Succeeded)
                    {
                        return validacao;
                    }

                    // ======================================
                    // VALIDAR LOJA
                    // ======================================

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

                    // ======================================
                    // PREPARAR USUÁRIO
                    // ======================================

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

                        LojaId = lojaId
                    };

                    // ======================================
                    // CRIAR CONTA NO IDENTITY
                    // ======================================

                    var resultadoCadastro =
                        await _userManager.CreateAsync(
                            usuario,
                            senha);

                    if (!resultadoCadastro.Succeeded)
                    {
                        return resultadoCadastro;
                    }

                    // ======================================
                    // ATRIBUIR PERFIL
                    // ======================================

                    var resultadoPerfil =
                        await _userManager.AddToRoleAsync(
                            usuario,
                            perfil);

                    if (!resultadoPerfil.Succeeded)
                    {
                        _logger.LogWarning(
                            "Falha na atribuição do perfil {Perfil}.",
                            perfil);

                        return IdentityResult.Failed(
                            CriarErro(
                                "Cadastro",
                                "Não foi possível atribuir o perfil."));
                    }

                    // ======================================
                    // CADASTRAR REGISTRO DO ENTREGADOR
                    // ======================================

                    if (dadosEntregador != null)
                    {
                        var entregador =
                            new EntregadorModel
                            {
                                LojaId = lojaId!.Value,

                                UserId = usuario.Id,

                                Nome = nome,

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

                    usuarioCriadoId = usuario.Id;

                    return IdentityResult.Success;
                },
                cancellationToken);

            // ==========================================
            // AUDITORIA APÓS CONFIRMAR A TRANSAÇÃO
            // ==========================================

            if (resultado.Succeeded)
            {
                _logger.LogInformation(
                    "Usuário criado com sucesso. " +
                    "UserId: {UserId}, " +
                    "Perfil: {Perfil}, " +
                    "LojaId: {LojaId}",
                    usuarioCriadoId,
                    perfil,
                    lojaId);
            }

            return resultado;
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
