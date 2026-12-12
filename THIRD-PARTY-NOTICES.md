# Avisos de terceiros

O Quillio é distribuído sob a [licença MIT](LICENSE) e usa os componentes abaixo. Todos têm licenças permissivas,
compatíveis com a MIT. Ao distribuir o Quillio compilado (instalador, `.zip`, release), inclua este arquivo e a
pasta [`licenses/`](licenses/).

| Componente | Versão | Uso no Quillio | Licença | Texto |
| --- | --- | --- | --- | --- |
| [PDFium](https://pdfium.googlesource.com/pdfium/) | o `pdfium.dll` do Docnet.Core 2.6.0 | abrir, renderizar e, como alternativa, editar páginas | BSD-3-Clause e Apache-2.0, com bibliotecas embutidas sob licenças próprias (libpng, libtiff, Anti-Grain Geometry, Little CMS, libjpeg-turbo, OpenJPEG, ICU, entre outras) | [licenses/PDFium-LICENSE.txt](licenses/PDFium-LICENSE.txt) |
| [Docnet.Core](https://github.com/GowenGit/docnet) | 2.6.0 | só fornece o `pdfium.dll` | MIT | abaixo |
| [PDFsharp](https://docs.pdfsharp.net/) | 6.2.4 | editar páginas em memória (motor principal) | MIT | abaixo |

Só para desenvolvimento, fora do aplicativo distribuído: xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT) e
coverlet.collector (MIT).

## Atenção à versão do PDFsharp

O PDFsharp está **fixado na 6.2.4**, a última versão MIT. A partir da 6.5.0 ele passou a ser AGPL-3.0 e verifica
a licença em tempo de execução (`PdfSharpLicenseException`). Atualizar mudaria as obrigações de quem distribui o
Quillio. Não atualize sem uma decisão explícita do mantenedor (ver `AGENTS.md`).

## Docnet.Core: licença MIT

```
MIT License

Copyright (c) 2018 Modestas Petravicius

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## PDFsharp 6.2.4: licença MIT

Texto do arquivo `LICENSE` da tag `v6.2.4` do [repositório do PDFsharp](https://github.com/empira/PDFsharp/blob/v6.2.4/LICENSE).

```
Copyright (c) 2001-2026 empira Software GmbH, Troisdorf (Cologne Area), Germany

http://docs.pdfsharp.net

MIT License

Permission is hereby granted, free of charge, to any person obtaining a
copy of this software and associated documentation files (the "Software"),
to deal in the Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, sublicense,
and/or sell copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included
in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER 
DEALINGS IN THE SOFTWARE.
```
