using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Data;
using System.Net.Mail;
using System.Text;
using WebApplicationPods.Data;
using WebApplicationPods.Models;
using WebApplicationPods.Utils;

namespace WebApplicationPods.Infra;

public static class AdminProvisioningCommand
{
    private const string AdminRole = "Admin";

    public static async Task<int> RunAsync(IServiceProvider services)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Use um terminal interativo. Não passe a senha por argumentos ou arquivos.");
            return 1;
        }

        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BancoContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<int>>>();

            // Não migra o banco nem inicia o servidor neste modo.
            if (!await db.Database.CanConnectAsync() ||
                (await db.Database.GetPendingMigrationsAsync()).Any())
            {
                Console.Error.WriteLine("Banco indisponível ou com migrações pendentes. Prepare o esquema antes de continuar.");
                return 1;
            }

            var role = await roles.FindByNameAsync(AdminRole);
            if (role is null)
            {
                Console.Error.WriteLine("Perfil Admin ausente. Execute a inicialização segura dos perfis primeiro.");
                return 1;
            }

            if (await db.UserRoles.AnyAsync(x => x.RoleId == role.Id))
            {
                Console.Error.WriteLine("Já existe um administrador. Nenhuma conta foi criada ou alterada.");
                return 1;
            }

            var connection = db.Database.GetDbConnection();
            Console.WriteLine($"Servidor: {connection.DataSource}");
            Console.WriteLine($"Banco: {connection.Database}");
            if (!string.Equals(ReadField("Digite CRIAR para confirmar o banco selecionado"), "CRIAR", StringComparison.Ordinal))
            {
                Console.WriteLine("Operação cancelada.");
                return 1;
            }

            var nome = ReadField("Nome completo");
            var cpf = ReadField("CPF (11 dígitos, sem pontuação)");
            var telefone = ReadField("Telefone com DDD (10 ou 11 dígitos, sem +55)");
            var email = ReadField("E-mail");

            if (nome.Length is < 1 or > 150 ||
                cpf.Length != 11 || !IsAsciiDigits(cpf) || !CpfValidator.EhCpfValido(cpf) ||
                telefone.Length is not (10 or 11) || !IsAsciiDigits(telefone) ||
                email.Length > 254 || !MailAddress.TryCreate(email, out var address) ||
                !string.Equals(email, address.Address, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Dados inválidos. Confira nome, CPF, telefone e e-mail.");
                return 1;
            }

            var senha = ReadPassword("Senha (mínimo de 12 caracteres)");
            var confirmacao = ReadPassword("Confirme a senha");
            if (senha.Length < 12 || !string.Equals(senha, confirmacao, StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Senha insuficiente ou confirmação diferente.");
                return 1;
            }

            // Nenhuma transação fica aberta enquanto o operador digita os dados.
            // SERIALIZABLE protege a verificação e a criação contra execuções concorrentes.
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            if (!await db.Roles.AnyAsync(r => r.Id == role.Id && r.NormalizedName == role.NormalizedName) ||
                await db.UserRoles.AnyAsync(x => x.RoleId == role.Id))
            {
                Console.Error.WriteLine("O perfil Admin mudou ou já foi atribuído. Operação cancelada.");
                return 1;
            }

            var normalizedEmail = users.NormalizeEmail(email);
            var normalizedCpf = users.NormalizeName(cpf);
            if (await users.Users.AnyAsync(u =>
                u.CPF == cpf || u.CPF == telefone ||
                u.NormalizedUserName == normalizedCpf ||
                u.PhoneNumber == cpf || u.PhoneNumber == "55" + cpf || u.PhoneNumber == "+55" + cpf ||
                u.PhoneNumber == telefone || u.PhoneNumber == "55" + telefone || u.PhoneNumber == "+55" + telefone ||
                u.NormalizedEmail == normalizedEmail))
            {
                Console.Error.WriteLine("CPF, telefone ou e-mail já utilizado. Nenhuma conta existente será promovida.");
                return 1;
            }

            var admin = new ApplicationUser
            {
                Nome = nome,
                CPF = cpf,
                UserName = cpf,
                PhoneNumber = telefone,
                Email = email,
                EmailConfirmed = false,
                PhoneNumberConfirmed = false,
                TwoFactorEnabled = false,
                LockoutEnabled = true,
                LojaId = null
            };

            var created = await users.CreateAsync(admin, senha);
            if (!created.Succeeded)
                return ReportFailure("Falha na criação do administrador", created);

            var assigned = await users.AddToRoleAsync(admin, AdminRole);
            if (!assigned.Succeeded)
                return ReportFailure("Falha na atribuição do perfil", assigned);

            await transaction.CommitAsync();
            Console.WriteLine("Administrador criado com sucesso. E-mail e telefone ainda não verificados; MFA ainda não configurado.");
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Operação cancelada.");
            return 1;
        }
        catch (Exception)
        {
            // Não imprimir exceções que possam conter dados pessoais ou configuração sensível.
            Console.Error.WriteLine("Falha no provisionamento. Verifique o banco e o estado da conta antes de tentar novamente.");
            return 1;
        }
    }

    private static int ReportFailure(string message, IdentityResult result)
    {
        Console.Error.WriteLine($"{message}: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        return 1;
    }

    private static bool IsAsciiDigits(string value) => value.All(c => c >= '0' && c <= '9');

    private static string ReadField(string label)
    {
        Console.Write($"{label}: ");
        return (Console.ReadLine() ?? throw new OperationCanceledException()).Trim();
    }

    private static string ReadPassword(string label)
    {
        Console.Write($"{label}: ");
        var buffer = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return buffer.ToString();
            }
            if (key.Key == ConsoleKey.Escape)
            {
                Console.WriteLine();
                throw new OperationCanceledException();
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0) buffer.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar))
            {
                if (buffer.Length >= 256)
                    throw new OperationCanceledException();
                buffer.Append(key.KeyChar);
            }
        }
    }
}
