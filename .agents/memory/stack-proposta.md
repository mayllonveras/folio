---
name: stack-proposta
description: Stack do Folio (WPF, PDFium, PDFsharp 6.2.4), WPF ainda não confirmado pelo usuário
type: project
---

Stack adotada provisoriamente em 2026-12-10, **WPF ainda sem confirmação do usuário**
(alternativa: WinUI 3): C# / .NET 8 com **WPF**, **PDFium** para exibir páginas (já
integrado, ver [[renderizacao-pdfium]]), **PDFsharp 6.2.4 (MIT)** para remover, inserir e criar páginas em
branco. O iText foi descartado por ser AGPL.

**Por quê:** WPF é mais maduro e tem mais exemplos. A versão do PDFsharp importa: a
6.5.0 e a 7.0 preview passaram a AGPL-3.0 e lançam `PdfSharpLicenseException` em
`new PdfDocument()`. A 6.2.4 é a última MIT verificada (consultei o nuspec no NuGet).
**Como aplicar:** nunca atualize o PDFsharp além da 6.2.x sem o usuário decidir sobre a
licença. Se a escolha de WPF vs WinUI 3 ainda estiver pendente, pergunte antes de
construir a interface. O .NET 8 SDK (8.0.428) foi instalado via winget nesta máquina
com autorização do usuário.

Relacionado: [[projeto-nome-folio]].
