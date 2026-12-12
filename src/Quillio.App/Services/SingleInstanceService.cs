using System.IO;
using System.IO.Pipes;
using System.Text;

namespace Quillio.App.Services;

/// <summary>
/// Garante uma única instância do Quillio por usuário: a primeira instância abre um pipe nomeado para
/// receber caminhos de PDF enviados pelo Explorador quando o usuário abre outro arquivo; instâncias
/// seguintes encaminham o argumento e encerram sem abrir outra janela.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private readonly string _pipeName;
    private readonly Mutex _mutex;
    private readonly bool _isPrimary;
    private CancellationTokenSource? _listenCts;
    private Task? _listenTask;
    private bool _disposed;

    public SingleInstanceService(string? channelName = null)
    {
        var suffix = string.IsNullOrWhiteSpace(channelName)
            ? SanitizeName(Environment.UserName)
            : SanitizeName(channelName);

        _pipeName = $"Quillio.SingleInstance.{suffix}";
        _mutex = new Mutex(initiallyOwned: true, $@"Local\{_pipeName}", out _isPrimary);
    }

    public bool IsPrimary => _isPrimary;

    /// <summary>Começa a escutar mensagens de novas instâncias (só deve ser chamado na instância primária).</summary>
    public void StartListening(Action<string> onMessageReceived)
    {
        ArgumentNullException.ThrowIfNull(onMessageReceived);
        if (!_isPrimary || _disposed || _listenCts is not null) return;

        _listenCts = new CancellationTokenSource();
        _listenTask = ListenLoopAsync(onMessageReceived, _listenCts.Token);
    }

    /// <summary>Envia o caminho do arquivo (ou vazio para apenas focar a janela) para a instância primária.</summary>
    public async Task<bool> SendToPrimaryAsync(string? message, int timeoutMs = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(timeoutMs).ConfigureAwait(false);
            using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: false);
            await writer.WriteLineAsync(message ?? string.Empty).ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(Action<string> onMessageReceived, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
                var message = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (message is not null)
                    onMessageReceived(message);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                // Cliente desconectou antes de concluir: volta a aguardar a próxima conexão.
            }
        }
    }

    private static string SanitizeName(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_listenCts is not null)
        {
            _listenCts.Cancel();
            try { _listenTask?.Wait(500); } catch { /* encerramento */ }
            _listenCts.Dispose();
            _listenCts = null;
        }

        if (_isPrimary)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { /* já liberado */ }
        }

        _mutex.Dispose();
    }
}
