---
name: stack-proposta
description: Stack do Folio confirmada pelo usuário: WPF, PDFium para renderizar, PDFsharp 6.2.4 para editar
type: project
---

Stack **confirmada pelo usuário em 2026-12-10**: C# / .NET 8 com **WPF** (e não WinUI 3), **PDFium** para exibir
páginas (já integrado, ver [[renderizacao-pdfium]]) e **PDFsharp 6.2.4 (MIT)** para editar páginas (ver
[[motor-de-edicao]]). O iText foi descartado por ser AGPL.

**Por quê WPF:** o Core não depende de UI (405 linhas) e a interface WPF tem 998 linhas em 10 arquivos, já
funcionando e verificada na tela; WPF é mais maduro e documentado para o que o roteiro pede (camadas de anotação,
arrastar miniaturas, impressão). Migrar para WinUI 3 agora só atrasaria e reproduziria o que já existe.
**Por quê PDFsharp 6.2.4:** a versão importa: a
6.5.0 e a 7.0 preview passaram a AGPL-3.0 e lançam `PdfSharpLicenseException` em
`new PdfDocument()`. A 6.2.4 é a última MIT verificada (consultei o nuspec no NuGet).
**Como aplicar:** nunca atualize o PDFsharp além da 6.2.x sem o usuário decidir sobre a
licença. Não proponha migrar para WinUI 3 sem o usuário pedir. O .NET 8 SDK (8.0.428) foi instalado via winget nesta máquina
com autorização do usuário.

Relacionado: [[projeto-nome-folio]].
