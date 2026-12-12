using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
using WebApplicationPods.Models;
using WebApplicationPods.ViewModels;

namespace WebApplicationPods.Services.Interface
{
    public interface IUsuarioAppService
    {
        Task<IdentityResult> CriarAsync(
            string nome,
            string cpf,
            string telefone,
            string? email,
            string senha,
            string? perfil,
            CancellationToken cancellationToken = default);

        Task<IdentityResult> CriarEntregadorAsync(
            int lojaId,
            EntregadorCreateViewModel vm,
            CancellationToken cancellationToken = default);

        Task<IdentityResult> EditarLojistaAsync(
            ClaimsPrincipal ator,
            LojistaEditViewModel vm,
            CancellationToken cancellationToken = default);

        Task<IdentityResult> EditarEntregadorAsync(
            ClaimsPrincipal ator,
            int lojaId,
            EntregadorEditViewModel vm,
            CancellationToken cancellationToken = default);

        Task<IdentityResult> RedefinirSenhaLojistaAsync(
            ClaimsPrincipal ator,
            int usuarioId,
            string? novaSenha,
            CancellationToken cancellationToken = default);

        Task<IdentityResult> ExcluirLojistaAsync(
            ClaimsPrincipal ator,
            int usuarioId,
            CancellationToken cancellationToken = default);

        Task<IdentityResult> ExcluirEntregadorAsync(
            ClaimsPrincipal ator,
            int lojaId,
            int entregadorId,
            CancellationToken cancellationToken = default);

        Task<IdentityResult> AlternarAtivoEntregadorAsync(
            ClaimsPrincipal ator,
            int lojaId,
            int entregadorId,
            CancellationToken cancellationToken = default);
    }
}
