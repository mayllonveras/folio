# Política de segurança

## Versões com suporte

O Quillio ainda não tem versão lançada. As correções de segurança entram na branch `main`.

## Como relatar uma falha

**Não abra issue pública.** Relate em particular pela aba
[Security → Report a vulnerability](https://github.com/mayllonveras/folio/security/advisories/new) do repositório.

Inclua, se possível:

- o que acontece e qual o impacto (por exemplo, um PDF que faz o Quillio travar, executar código ou ler arquivos
  que não deveria);
- os passos para reproduzir e a versão (commit) usada;
- um PDF de exemplo **sem dados pessoais**.

O mantenedor responde assim que possível. Depois da correção, o relato pode ser publicado com o
devido crédito, se você quiser.

## Escopo

O Quillio abre PDFs de origem desconhecida, então interessam especialmente falhas na leitura e renderização de PDFs
(PDFium, PDFsharp) e no tratamento de arquivos. Falhas nas próprias bibliotecas devem ser relatadas também aos
projetos de origem: [PDFium](https://pdfium.googlesource.com/pdfium/) e [PDFsharp](https://github.com/empira/PDFsharp).
