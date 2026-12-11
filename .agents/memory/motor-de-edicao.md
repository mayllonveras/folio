---
name: motor-de-edicao
description: Decisão de usar o PDFsharp 6.2.4 para editar páginas em memória e o PDFium só para renderizar
type: project
---

A edição de páginas em memória (issue #1) usa o **PDFsharp 6.2.4 (MIT)**; o PDFium fica só para renderizar.
O motor de edição deve ficar atrás de uma interface pequena (ex.: `IPdfEditor`), trocável sem mexer no app.

**Por quê:** (1) `PdfOperations` já está implementado e testado com PDFsharp; (2) o PDFsharp salva num
`MemoryStream`, enquanto `FPDF_SaveAsCopy` exige um callback nativo (risco que já nos custou uma queda, ver
[[renderizacao-pdfium]]); (3) o `pdfium.dll` do Docnet 2.6.0 não tem `FPDF_MovePages` (conferido), e o PDFsharp
tem `PdfPages.MovePage`, `InsertRange`, `RemoveAt` e `PdfPage.Rotate` (conferido por reflexão).

**Ressalvas (não testadas):** o PDFsharp reescreve o arquivo inteiro e pode alterar ou perder recursos de PDFs
incomuns (XFA, assinaturas digitais, algumas proteções) ou recusar PDFs malformados que o PDFium abre.
**Como aplicar:** antes de fechar a #1, validar a ida e volta (abrir, editar, salvar, reabrir) com 5 a 10 PDFs
variados. As anotações (#10) provavelmente precisarão do PDFium, então um caminho híbrido é possível.
Decidido em 2026-12-10 (o usuário aprovou registrar a recomendação).

Relacionado: [[roteiro-nas-issues]], [[stack-proposta]].
