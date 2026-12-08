namespace WebApplicationPods.ViewModels
{
    public sealed class SegurancaEmailViewModel
    {
        public string? Email { get; set; }

        public bool Confirmado { get; set; }

        public bool PodeEnviar { get; set; }

        public bool EmailIndisponivel { get; set; }
    }

    public sealed class ConfirmacaoEmailViewModel
    {
        public int UserId { get; set; }

        public string Email { get; set; } = string.Empty;

        public string Token { get; set; } = string.Empty;

        public bool ExibirFormulario { get; set; }

        public bool Confirmado { get; set; }

        public string? Mensagem { get; set; }
    }
}
