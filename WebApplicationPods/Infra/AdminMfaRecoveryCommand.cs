using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Data;
using System.Text;
using WebApplicationPods.Data;
using WebApplicationPods.Models;

namespace WebApplicationPods.Infra;

public static class AdminMfaRecoveryCommand
{
    private const string AdminRole = "Admin";

    public static async Task<int> RunAsync(
        IServiceProvider services)
    {
        // Permite somente execução em terminal interativo.
        if (Console.IsInputRedirected ||
            Console.IsOutputRedirected ||
            Console.IsErrorRedirected)
        {
            return Falha(
                "Execute este comando em um terminal interativo.");
        }

        try
        {
            await using var scope = services.CreateAsyncScope();

            var db = scope.ServiceProvider
                .GetRequiredService<BancoContext>();

            var users = scope.ServiceProvider
                .GetRequiredService<UserManager<ApplicationUser>>();

            // Não executar migrações neste comando.
            if (!await db.Database.CanConnectAsync() ||
                (await db.Database
                    .GetPendingMigrationsAsync()).Any())
            {
                return Falha(
                    "Banco indisponível ou com migrações pendentes.");
            }

            var connection = db.Database.GetDbConnection();

            Console.WriteLine();
            Console.WriteLine("========================================");
            Console.WriteLine(" RECUPERAÇÃO ADMINISTRATIVA DO MFA");
            Console.WriteLine("========================================");
            Console.WriteLine();

            Console.WriteLine(
                $"Servidor: {connection.DataSource}");

            Console.WriteLine(
                $"Banco: {connection.Database}");

            Console.WriteLine();
            Console.WriteLine(
                "A operação substituirá o autenticador atual.");

            Console.WriteLine(
                "Todos os códigos de recuperação anteriores " +
                "serão invalidados.");

            Console.WriteLine();

            var confirmacao = ReadField(
                "Digite RECUPERAR para confirmar");

            if (!string.Equals(
                    confirmacao,
                    "RECUPERAR",
                    StringComparison.Ordinal))
            {
                return Falha("Operação cancelada.");
            }

            var cpf = ReadField(
                "CPF do administrador (11 dígitos)");

            if (cpf.Length != 11 ||
                !cpf.All(c => c >= '0' && c <= '9'))
            {
                return Falha("CPF inválido.");
            }

            var senha = ReadSecret(
                "Informe a senha atual do administrador");

            if (string.IsNullOrEmpty(senha))
            {
                return Falha("Senha inválida.");
            }

            string[] novosCodigos;
            int administradorId;

            // Todas as alterações de segurança precisam
            // ser confirmadas na mesma transação.
            await using (var transaction =
                await db.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable))
            {
                var encontrados = await users.Users
                    .Where(u => u.CPF == cpf)
                    .Take(2)
                    .ToListAsync();

                if (encontrados.Count != 1)
                {
                    return Falha(
                        "Conta administrativa não localizada " +
                        "ou cadastro ambíguo.");
                }

                var admin = encontrados[0];

                administradorId = admin.Id;

                // Permite recuperar somente Admin Master.
                if (admin.LojaId.HasValue ||
                    !await users.IsInRoleAsync(admin, AdminRole))
                {
                    return Falha(
                        "A conta não é um administrador Master.");
                }

                if (!await users.GetTwoFactorEnabledAsync(admin))
                {
                    return Falha(
                        "A conta ainda não possui MFA ativo. " +
                        "Utilize a configuração normal pelo painel.");
                }

                if (!await users.GetLockoutEnabledAsync(admin))
                {
                    return Falha(
                        "A proteção contra tentativas inválidas " +
                        "não está ativa nesta conta.");
                }

                if (await users.IsLockedOutAsync(admin))
                {
                    return Falha(
                        "Conta temporariamente bloqueada. " +
                        "Aguarde o término do bloqueio.");
                }

                // Confirma a senha atual sem alterá-la.
                var senhaValida =
                    !string.IsNullOrEmpty(admin.PasswordHash) &&
                    users.PasswordHasher.VerifyHashedPassword(
                        admin,
                        admin.PasswordHash,
                        senha) != PasswordVerificationResult.Failed;

                if (!senhaValida)
                {
                    var tentativa =
                        await users.AccessFailedAsync(admin);

                    if (!tentativa.Succeeded)
                    {
                        return Falha(
                            "Não foi possível registrar a tentativa.");
                    }

                    // Persiste somente a tentativa inválida.
                    await transaction.CommitAsync();

                    return Falha("Não foi possível validar a senha.");
                }

                // ==========================================
                // GERAR NOVA CHAVE DO AUTENTICADOR
                // ==========================================

                var resetResult =
                    await users.ResetAuthenticatorKeyAsync(admin);

                if (!resetResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível redefinir o autenticador.");
                }

                var novaChave =
                    await users.GetAuthenticatorKeyAsync(admin);

                if (string.IsNullOrWhiteSpace(novaChave))
                {
                    return Falha(
                        "Não foi possível gerar a nova chave.");
                }

                Console.WriteLine();
                Console.WriteLine("NOVA CONFIGURAÇÃO DO AUTENTICADOR");
                Console.WriteLine();

                Console.WriteLine(
                    "Abra seu aplicativo autenticador e " +
                    "escolha adicionar uma conta manualmente.");

                Console.WriteLine(
                    "Tipo de chave: baseada em tempo (TOTP)");

                Console.WriteLine(
                    "Nome da conta: Conveniencia Admin");

                Console.WriteLine();
                Console.WriteLine($"Chave: {novaChave}");
                Console.WriteLine();

                Console.WriteLine(
                    "Não compartilhe esta chave.");

                Console.WriteLine(
                    "Pressione ESC para cancelar a operação.");

                // ==========================================
                // VALIDAR NOVO AUTENTICADOR
                // ==========================================

                var codigo = ReadSecret(
                    "Informe o código do novo autenticador");

                codigo = codigo
                    .Trim()
                    .Replace(" ", "")
                    .Replace("-", "");

                if (codigo.Length != 6 ||
                    !codigo.All(c => c >= '0' && c <= '9'))
                {
                    return Falha(
                        "Código inválido. Operação revertida.");
                }

                var codigoValido =
                    await users.VerifyTwoFactorTokenAsync(
                        admin,
                        users.Options.Tokens
                            .AuthenticatorTokenProvider,
                        codigo);

                if (!codigoValido)
                {
                    return Falha(
                        "Não foi possível validar o novo " +
                        "autenticador. Operação revertida.");
                }

                // Garantir que o MFA permaneça ativo.
                var mfaResult =
                    await users.SetTwoFactorEnabledAsync(
                        admin, true);

                if (!mfaResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível manter o MFA ativo.");
                }

                // ==========================================
                // RENOVAR CÓDIGOS DE RECUPERAÇÃO
                // ==========================================

                var recoveryCodes =
                    await users
                        .GenerateNewTwoFactorRecoveryCodesAsync(
                            admin, 10);

                novosCodigos = recoveryCodes?.ToArray()
                    ?? Array.Empty<string>();

                if (novosCodigos.Length != 10)
                {
                    return Falha(
                        "Não foi possível gerar os códigos.");
                }

                // Reiniciar as tentativas inválidas.
                var resetTentativas =
                    await users.ResetAccessFailedCountAsync(admin);

                if (!resetTentativas.Succeeded)
                {
                    return Falha(
                        "Não foi possível reiniciar as tentativas.");
                }

                // Invalidar sessões e tokens anteriores.
                var stampResult =
                    await users.UpdateSecurityStampAsync(admin);

                if (!stampResult.Succeeded)
                {
                    return Falha(
                        "Não foi possível invalidar as sessões.");
                }

                await transaction.CommitAsync();
            }

            // ==========================================
            // EXIBIR RESULTADO
            // ==========================================

            Console.WriteLine();
            Console.WriteLine("========================================");
            Console.WriteLine(" RECUPERAÇÃO CONCLUÍDA COM SUCESSO");
            Console.WriteLine("========================================");
            Console.WriteLine();

            Console.WriteLine(
                "O autenticador anterior foi invalidado.");

            Console.WriteLine(
                "O MFA permanece ativo.");

            Console.WriteLine();
            Console.WriteLine("NOVOS CÓDIGOS DE RECUPERAÇÃO:");
            Console.WriteLine();

            foreach (var codigo in novosCodigos)
            {
                Console.WriteLine(codigo);
            }

            Console.WriteLine();
            Console.WriteLine(
                "Guarde os códigos em um local seguro.");

            Console.WriteLine(
                "Cada código pode ser utilizado somente uma vez.");

            Console.WriteLine();

            // Registro operacional sem credenciais.
            Console.WriteLine(
                $"Evento: ADMIN_MFA_RECOVERED | " +
                $"UserId: {administradorId} | " +
                $"UTC: {DateTimeOffset.UtcNow:O}");

            return 0;
        }
        catch (OperationCanceledException)
        {
            return Falha("Operação cancelada.");
        }
        catch (Exception)
        {
            // Não registrar informações sensíveis da exceção.
            return Falha(
                "Falha durante a recuperação administrativa. " +
                "Verifique o estado da conta antes de tentar novamente.");
        }
    }

    // ==========================================
    // MÉTODOS AUXILIARES
    // ==========================================

    private static int Falha(string mensagem)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine(mensagem);

        return 1;
    }

    private static string ReadField(string label)
    {
        Console.Write($"{label}: ");

        return (Console.ReadLine()
            ?? throw new OperationCanceledException())
            .Trim();
    }

    private static string ReadSecret(string label)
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
                if (buffer.Length > 0)
                    buffer.Length--;

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                if (buffer.Length >= 1024)
                    throw new OperationCanceledException();

                buffer.Append(key.KeyChar);
            }
        }
    }
}