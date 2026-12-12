namespace WebApplicationPods.Payments
{
    public sealed record PixConferenciaResult(
        bool DadosConferem,
        bool Aprovado,
        string StatusProvedor,
        string Mensagem);
}