---
name: stack-proposta
description: Stack confirmada do Folio — WPF, PDFium para renderização e PDFsharp 6.2.4 (MIT) para edição de páginas
type: project
---

Stack confirmada pelo usuário em 2026-12-10: C# / .NET 8 com **WPF**, **PDFium** para exibir páginas
(já integrado, ver [[renderizacao-pdfium]]) e **PDFsharp 6.2.4 (MIT)** para edição de páginas em memória
(remover, inserir em branco, inserir de outro PDF e futuras operações de página). O iText foi descartado
por ser AGPL.

**Por quê:** WPF é mais maduro, já está funcionando no projeto e evita reescrita para WinUI 3. PDFsharp
6.2.4 foi mantido como motor de edição de páginas em memória na issue #1 porque é 100% gerenciado (zero
risco de queda nativa), já está implementado e suporta reordenação sem recriar o documento (o `pdfium.dll`
do Docnet.Core 2.6.0 não exporta `FPDF_MovePages`). A versão 6.2.4 é a última MIT verificada; a 6.5.0 e a
7.0 preview passaram a AGPL-3.0 e lançam `PdfSharpLicenseException` em `new PdfDocument()`.
**Como aplicar:** seguir construindo a interface em WPF; nunca atualizar o PDFsharp além da 6.2.x sem o
usuário decidir sobre a licença. O .NET 8 SDK (8.0.428) foi instalado via winget na máquina Windows com
autorização do usuário.

Relacionado: [[projeto-nome-folio]], [[renderizacao-pdfium]].
