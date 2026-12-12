---
name: renderizacao-pdfium
description: Por que o Quillio chama o PDFium direto (PdfiumNative) e não usa o leitor do Docnet; regras de thread e buffer
type: project
---

O `PdfRenderer` do Quillio chama o PDFium diretamente por `DllImport` (`PdfiumNative.cs`) numa thread
dedicada (`PdfiumThread`), com o buffer do PDF fixado no heap de objetos fixados. O pacote Docnet.Core
só fornece o `pdfium.dll`.

**Por quê:** o leitor de alto nível do Docnet (`DocLib.GetDocReader`) derrubava o processo de testes
com `AccessViolationException` em `FPDF_ExitFormFillEnvironment` ao fechar documentos: 5 de 8 e depois
18 de 20 execuções da suíte. Foram descartadas por teste: afinidade de thread, buffer movido pelo GC,
finalizadores e compactação do GC (um programa isolado só com o Docnet nunca reproduziu). A queda só
aparecia dentro do processo de testes, em combinação (ex.: renderizar página gigante antes de usar várias
threads). Chamar o PDFium sem criar o ambiente de formulários resolveu: 30 de 30 execuções estáveis.
A abertura de um PDF de 3000 páginas também caiu de 3,4 s para 1,1 s.

**Como aplicar:** não volte a usar `IDocReader`/`DocLib` do Docnet. Toda chamada nativa vai por
`PdfiumThread.Run`. Ao mexer no renderizador, rode a suíte ~30 vezes e procure "anulada", "AccessViolation"
ou "Fatal error": o resumo do `dotnet test` mostra "Aprovado: N" mesmo quando o processo caiu no meio.
Decidido e verificado em 2026-12-10.

Relacionado: [[stack-proposta]].
