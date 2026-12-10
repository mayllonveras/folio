# Folio — instruções para agentes de IA

Este arquivo é a **fonte única de regras** do projeto, lido por qualquer agente
(Claude Code, Antigravity, Codex, Cursor etc.). Não duplique regras em
`CLAUDE.md`, `GEMINI.md` ou configurações privadas de cada ferramenta: edite aqui.

## O que é o Folio

App nativo para Windows que emula as funcionalidades do Preview (Pré-visualização)
do macOS para PDF. Escopo inicial:

- visualizar PDF;
- anotar: marcar/destacar e escrever sobre o PDF;
- inserir páginas de um PDF dentro de outro;
- inserir páginas em branco;
- remover páginas.

## Stack

> **Pendente de confirmação do usuário:** WPF (adotado provisoriamente no esqueleto)
> ou WinUI 3. Quando decidido, registre em `.agents/memory/` e atualize esta seção.

- C# / .NET 8, WPF. Solução `Folio.sln`:
  - `src/Folio.App`: interface WPF;
  - `src/Folio.Core`: operações de PDF (remover, inserir em branco, inserir de outro PDF), sem UI;
  - `tests/Folio.Core.Tests`: testes xUnit do Core.
- Exibição de PDF: PDFium (ainda não adicionado).
- Manipulação de páginas: **PDFsharp fixado em `6.2.4` (MIT)**. **Não atualize** para
  6.5.0 ou 7.x: a partir da 6.5.0 a licença é AGPL-3.0 e a biblioteca falha em tempo de
  execução com `PdfSharpLicenseException`.
- Evitar bibliotecas AGPL (ex.: iText) sem decisão explícita do usuário.

### Comandos

O .NET SDK pode não estar no PATH da sessão; se preciso, use `$env:PATH += ";C:\Program Files\dotnet"`.

```powershell
dotnet build Folio.sln
dotnet test Folio.sln
dotnet run --project src/Folio.App
```

## Idioma

- Converse com o usuário em português do Brasil, com acentuação correta.
- Código, identificadores e commits podem ficar em inglês; comentários e
  documentação voltada ao usuário em português.

## Memória compartilhada entre agentes

A memória do projeto vive **no repositório**, em `.agents/memory/`, para que todos
os agentes leiam e escrevam o mesmo conteúdo. Não guarde fatos do projeto apenas na
memória privada de uma ferramenta (por exemplo `~/.claude/...`), pois os outros
agentes não a enxergam.

Protocolo:

1. **No início de cada sessão**, leia `.agents/memory/MEMORY.md` (índice) e os
   arquivos que parecerem relevantes para a tarefa.
2. **Salve** quando o usuário tomar uma decisão, der uma preferência/correção ou
   surgir um fato que não dá para deduzir do código ou do histórico do git.
3. **Um fato por arquivo**, em `.agents/memory/<slug-curto>.md`, com este formato:

   ```markdown
   ---
   name: <slug-curto>
   description: <resumo de uma linha, usado para decidir relevância>
   type: user | feedback | project | reference
   ---

   <o fato. Em feedback/project, acrescente linhas **Por quê:** e **Como aplicar:**>
   ```

4. **Atualize o índice** `MEMORY.md` com uma linha por memória:
   `- [Título](arquivo.md) — gancho curto`. O índice não contém conteúdo, só ponteiros.
5. Antes de criar, procure se já existe memória sobre o assunto e atualize-a.
   Apague memórias que se mostrarem erradas.
6. Não salve segredos, tokens, senhas nem dados pessoais do usuário.
7. Memórias são fotografias do momento em que foram escritas: confirme no código
   antes de recomendar algo com base em uma.
8. Commits de memória devem ser pequenos e separados do código quando possível,
   para evitar conflitos entre agentes trabalhando ao mesmo tempo.

## Fluxo de trabalho

- Não faça `git push` nem crie PRs sem o usuário pedir. Commits locais, só quando pedido.
- Não commite `.claude/settings.local.json`, `bin/`, `obj/`, `.vs/` ou arquivos de segredo.
- Antes de instalar ferramentas ou baixar arquivos, avise o usuário.
