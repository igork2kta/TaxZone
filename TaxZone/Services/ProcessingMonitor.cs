
using System.ComponentModel;
using System.Data;
using TaxZone.Data;
using TaxZone.DTO;
using TaxZone.Infrastructure;
namespace TaxZone.Services
{

    public enum ProcessType
    {
        SAFX04,
        SAFX42,
        SAFX43,
        SAFX2013
    }

    public enum ValidationStatus
    {
        NaoIniciado,
        Validando,
        Concluido,
        Erro
    }

    public class ValidationItem
    {
        public string BtnAcao {get;set;} = "Iniciar";
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Empresa { get; set; }
        public ProcessType Processo { get; set; }
        public ValidationStatus Status { get; set; }
        public CancellationTokenSource? CancellationTokenSource { get; set; }
        public object Parametros { get; set; }
    }

    public static class ProcessingMonitor
    {
        private static readonly NotifyIcon _notifyIcon = new()
        {
            Icon = SystemIcons.Information,
            Visible = true
        };

        public static BindingList<ValidationItem> Processos { get; }
            = new();

        public static void Adicionar(ValidationItem processo)
        {
            processo.Status = ValidationStatus.NaoIniciado;

            Processos.Add(processo);
        }

        public static void Remover(ValidationItem processo)
        {
            processo.CancellationTokenSource?.Cancel();

            Processos.Remove(processo);
        }

        public static void MonitoringQuestion(string? empresa, ProcessType processType, object parametros)
        {

            var resposta = MessageBox.Show("Deseja monitorar essa execução?", "Pergunta", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (resposta == DialogResult.Yes)
            {
                if (string.IsNullOrEmpty(empresa))
                {
                    MessageBox.Show("Selecione pelo uma empresa para executar a função de monitoramento.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                Adicionar(
                        new ValidationItem
                        {
                            Empresa = empresa,
                            Processo = processType,
                            Parametros = parametros
                        });
            }
        }

        public static async Task IniciarValidacao(ValidationItem processo)
        {
            using var cancelamento = new CancellationTokenSource();
            processo.CancellationTokenSource = cancelamento;
            var token = cancelamento.Token;

            try
            {
                AtualizarStatus(processo, ValidationStatus.Validando, "Cancelar");

                while (true)
                {
                    int pendentes = await Task.Run(() => ConsultarPendentes(processo, token), token);
                    token.ThrowIfCancellationRequested();

                    if (pendentes == 0)
                    {
                        AtualizarStatus(processo, ValidationStatus.Concluido, "Remover");

                        if (Globais.jobAutomatico)
                        {
                            TaxApiResponse resposta = await ApiTax.ProgramarJob(processo.Empresa, null, null);

                            if (!resposta.Success)
                                _notifyIcon.ShowBalloonTip(
                                   7000,
                                   "Concluído",
                                   $"Processamento {processo.Processo} para {processo.Empresa} concluído com sucesso!\n Erro ao programar JOB automático: {resposta.Message}.",
                                   ToolTipIcon.Info);
                            
                            else
                                _notifyIcon.ShowBalloonTip(
                                       7000,
                                       "Concluído",
                                       $"Processamento {processo.Processo} para {processo.Empresa} concluído com sucesso!\n JOB automático programado com sucesso.",
                                       ToolTipIcon.Info);

                        }
                        else
                        {
                            _notifyIcon.ShowBalloonTip(
                                   7000,
                                   "Concluído",
                                   $"Processamento {processo.Processo} para {processo.Empresa} concluído com sucesso!\n JOB automático desativado.",
                                   ToolTipIcon.Info);

                        }

                        return;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(10), token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // O cancelamento solicitado pelo usuário já removeu o item da grade.
            }
            catch (Exception ex)
            {
                Logger.Log(processo.Empresa, $"Falha ao monitorar {processo.Processo}: {ex.Message}");
                if (!token.IsCancellationRequested)
                    AtualizarStatus(processo, ValidationStatus.Erro, "Remover");
            }
            finally
            {
                processo.CancellationTokenSource = null;
            }
        }

        private static void AtualizarStatus(ValidationItem processo, ValidationStatus status, string acao)
        {
            processo.Status = status;
            processo.BtnAcao = acao;

            int indice = Processos.IndexOf(processo);
            if (indice >= 0)
                Processos.ResetItem(indice);
        }

        private static int ConsultarPendentes(ValidationItem processo, CancellationToken token)
        {
            string sql;

            if(processo.Processo == ProcessType.SAFX2013)
            {
                sql = @"SELECT COUNT(1) FROM(
                        SELECT IND_SINCRONISMO_FISCAL
                        FROM TIPO_ITEM_CONTA 
                        WHERE IND_SINCRONISMO_FISCAL = 'S'

                        UNION ALL

                        SELECT IND_SINCRONISMO_FISCAL
                        FROM TAXA
                        WHERE IND_SINCRONISMO_FISCAL = 'S')";

                var bancoFar = Empresa.GetBancoFar(processo.Empresa);

                DataTable dtfar = DataAccess.ExecuteQuery(
                    Config.DatabaseUserFar,
                    Config.DatabasePasswordFar,
                    bancoFar.database,
                    bancoFar.owner,
                    sql);

                if(Convert.ToInt32(dtfar.Rows[0][0]) > 0) return Convert.ToInt32(dtfar.Rows[0][0]);
            }

            token.ThrowIfCancellationRequested();
            sql = MontarQuery(processo);

            var banco = Empresa.GetBancoMsa(processo.Empresa);

            DataTable dt = DataAccess.ExecuteQuery(
                Config.DatabaseUserMsa,
                Config.DatabasePasswordMsa,
                banco.database,
                banco.owner,
                sql);

            return Convert.ToInt32(dt.Rows[0][0]);
        }

        private static string MontarQuery(ValidationItem processo)
        {
            switch (processo.Processo)
            {
                case ProcessType.SAFX04:

                    var p04 = (Safx04_2013Parametros)processo.Parametros;

                    return string.Format(
                        Queries.pendentesSafx04,
                        p04.Codigos);

                case ProcessType.SAFX2013:

                    var p2013 = (Safx04_2013Parametros)processo.Parametros;

                    return string.Format(
                        Queries.pendentesSafx2013,
                        string.Join(",", p2013.Codigos));

                case ProcessType.SAFX42:

                    var p42 = (DocumentoFiscalParametros)processo.Parametros;

                    return string.Format(
                        Queries.pendentesSafx42,
                        Empresa.GetCodEmpresa(processo.Empresa),
                        string.Join(",", Empresa.GetEstabelecimentos(processo.Empresa)),
                        string.Join(",", p42.Notas),
                        p42.DataInicial.ToString("yyyyMMdd"),
                        p42.DataFinal.ToString("yyyyMMdd"));

                case ProcessType.SAFX43:

                    var p43 = (DocumentoFiscalParametros)processo.Parametros;

                    return string.Format(
                        Queries.pendentesSafx43,
                        Empresa.GetCodEmpresa(processo.Empresa),
                        string.Join(",", Empresa.GetEstabelecimentos(processo.Empresa)),
                        string.Join(",", p43.Notas),
                        p43.DataInicial.ToString("yyyyMMdd"),
                        p43.DataFinal.ToString("yyyyMMdd"));

                default:
                    throw new Exception("Processo não suportado");
            }
        }

    }


}
