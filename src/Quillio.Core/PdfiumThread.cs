using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Quillio.Core;

/// <summary>
/// Executa todas as chamadas ao PDFium numa única thread dedicada.
/// O PDFium não é thread-safe, e abrir um documento numa thread e fechá-lo em outra corrompe memória
/// nativa (observado como <see cref="AccessViolationException"/> em FPDF_ExitFormFillEnvironment).
/// Usar sempre a mesma thread resolve as duas coisas: serializa as chamadas e mantém a afinidade.
/// </summary>
internal static class PdfiumThread
{
    private static readonly BlockingCollection<Action> Queue = new();
    private static readonly Thread Worker = StartWorker();

    private static Thread StartWorker()
    {
        var thread = new Thread(() =>
        {
            foreach (var work in Queue.GetConsumingEnumerable())
                work();
        })
        {
            Name = "Quillio PDFium",
            IsBackground = true, // não impede o processo de encerrar
        };
        thread.Start();
        return thread;
    }

    /// <summary>Executa <paramref name="function"/> na thread do PDFium e espera o resultado. Exceções são repassadas.</summary>
    public static T Run<T>(Func<T> function)
    {
        if (Thread.CurrentThread == Worker)
            return function(); // chamada aninhada: já estamos na thread certa

        T result = default!;
        ExceptionDispatchInfo? error = null;
        using var done = new ManualResetEventSlim();

        Queue.Add(() =>
        {
            try { result = function(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            finally { done.Set(); }
        });

        done.Wait();
        error?.Throw();
        return result;
    }

    public static void Run(Action action) => Run<object?>(() =>
    {
        action();
        return null;
    });
}
