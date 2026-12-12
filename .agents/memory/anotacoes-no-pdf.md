---
name: anotacoes-no-pdf
description: Como o Quillio grava anotações (destaque, caixa de texto): PDFsharp com /AP e Helvetica WinAnsi; por que não o PDFium
type: project
---

Prova de conceito da issue #10 (2026-12-11). `PdfAnnotations` (Quillio.Core) grava `/Highlight` e `/FreeText` como
anotações padrão, montando o dicionário com o PDFsharp 6.2.4, sempre com aparência própria (`/AP /N`):

- **FreeText:** `/Contents` com o texto completo (UTF-16), `/DA` "/Helv N Tf r g b rg", `/BS /W 0` (sem isso a borda
  padrão é 1 pt), aparência com a Helvetica `/WinAnsiEncoding` nos `/Resources`. Quebra de linha calculada com a
  tabela de larguras da AFM da Helvetica; a caixa cresce para baixo a partir do topo, como no Preview.
- **Highlight:** `/QuadPoints` (superior esquerdo, superior direito, inferior esquerdo, inferior direito) e aparência
  com `/BM /Multiply`, para o texto embaixo continuar legível.

**Por quê não o PDFium:** testado com o `pdfium.so` do Docnet 2.6.0 (via Python/ctypes). `FPDFPage_CreateAnnot`,
`FPDFAnnot_SetRect`, `AppendAttachmentPoints` e `SetColor` funcionam, e um destaque sem `/AP` aparece no PDFium e no
Poppler (ambos geram a aparência). Mas `FPDFAnnot_SetAP` grava o fluxo sem `/Resources`: o PDFium desenha mesmo
assim e o Poppler não ("Unknown font tag 'Helv'"). `FPDFAnnot_AppendObject` só aceita Ink e Stamp, não FreeText.
**Por quê Helvetica WinAnsi:** dispensa embutir arquivo de fonte e cobre ç, ã, õ, é, ü, aspas curvas e travessão.
Fora dela (grego, emoji) a aparência mostra "?", mas `/Contents` guarda o texto inteiro.

**Verificado:** 10 testes (`PdfAnnotationsTests`) no Windows, suíte do Core 114/114 sem quedas; protótipo equivalente
desenhado igual no PDFium e no Poppler. **Não verificado:** Acrobat, Edge/Chrome (usam PDFium), Preview do macOS, e
se o Acrobat preserva a aparência ao editar. Páginas com `/Rotate` ou MediaBox fora da origem: as coordenadas são as do
espaço da página, quem converte é a interface (#11). PDFs que o PDFsharp não abre (2 de 768) ainda não têm alternativa.
Amostra para conferir à mão: rode os testes com `QUILLIO_POC_OUTPUT=<pasta>`.

Relacionado: [[motor-de-edicao]], [[renderizacao-pdfium]], [[roteiro-nas-issues]].
