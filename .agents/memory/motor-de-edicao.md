---
name: motor-de-edicao
description: Edição de páginas em memória: PDFsharp 6.2.4 primeiro e PDFium como alternativa automática, validado em 768 PDFs reais
type: project
---

A edição de páginas em memória (issue #1) usa o **PDFsharp 6.2.4 (MIT)** como motor principal e o **PDFium**
como alternativa automática (`FallbackPdfEditor`): se o PDFsharp lançar `PdfEditException`, tenta o PDFium. O
motor fica atrás de `IPdfEditor`, trocável sem mexer no app. O usuário aprovou o PDFsharp em 2026-12-10; a
alternativa com PDFium veio da validação abaixo.

**Validação (2026-12-10, 768 PDFs reais do usuário, só leitura, em memória):** abrir e renderizar: 768 de 768.
Acrescentar página em branco: PDFsharp 766, PDFium 768. Remover a primeira página (517 PDFs com mais de 1
página): PDFsharp 515, PDFium 517. Copiar páginas de outro PDF: PDFsharp 766, PDFium 747 (21 falhas). As falhas
são em arquivos **diferentes**, então os dois em sequência cobriram 100% nas três operações. PDFsharp não
processou 2 PDFs (`NotImplementedException: File streams...` e `PdfReaderException`); as 21 falhas de cópia do
PDFium não são formulários (0%): são PDFs simples e antigos, sem fluxos de objetos, causa não identificada.
O PDFium foi ~28% mais rápido. Metadados, marcadores, links, anotações, rotação e formulário sobrevivem nos dois
(testes com PDFs gerados).

**Cuidado ao interpretar fidelidade:** em 14 de 766 PDFs (digitalizações Canon e "Microsoft Print To PDF") a
renderização mudava depois de regravar, **com os dois motores**. Mas os bytes dos fluxos JPEG eram idênticos
(0 ausentes, 0 novos), e nos scans da Canon a versão regravada ficou mais próxima de uma referência independente
(30,8 contra 21,1 dB). Ou seja, não houve perda de dados: é o PDFium que desenha o original de outro jeito. A
causa exata não foi identificada e PDFs sintéticos não reproduzem. Compare bytes dos fluxos antes de acusar perda.

**Por quê PDFsharp primeiro:** já implementado e testado; salva em memória sem o callback nativo que
`FPDF_SaveAsCopy` exige (risco que já nos custou uma queda, ver [[renderizacao-pdfium]]). O `PdfiumEditor` usa
ponteiro de função estático (`UnmanagedCallersOnly`), sem delegate. O `pdfium.dll` do Docnet 2.6.0 não tem
`FPDF_MovePages`, e o PDFsharp tem `PdfPages.MovePage` (relevante para a issue #7, reordenar).
**Como aplicar:** não remova o PDFium nem troque a ordem sem refazer a validação com PDFs reais. Desde a #43,
a implementação com PDFsharp mora diretamente em `PdfSharpEditor` (sem a classe intermediária `PdfOperations`) e
o `EditableDocument` expõe só as operações de edição assíncronas (`ApplyAsync`, `RemovePagesAsync`,
`InsertBlankPageAsync`, `InsertPagesFromAsync`). As anotações (#10) usam o PDFsharp (ver [[anotacoes-no-pdf]]).
A validação foi feita fora do repositório; os testes versionados usam PDFs gerados.

Relacionado: [[roteiro-nas-issues]], [[stack-proposta]], [[renderizacao-pdfium]].
