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

> **Decidido (2026-12-10): a interface é WPF.** O usuário confirmou WPF em vez de WinUI 3. Não proponha
> migrar para WinUI 3 sem o usuário pedir. Um tema escuro/Fluent entra pela issue #30, dentro do WPF.

- C# / .NET 8, **WPF** (confirmado pelo usuário). Solução `Folio.sln`:
  - `src/Folio.App`: interface WPF (MVVM sem bibliotecas extras). `MainViewModel` guarda o documento, o
    zoom e a página atual; `PageViewModel` renderiza a imagem e a miniatura sob demanda;
    `PageImageRenderer` renderiza fora da thread da interface;
  - `src/Folio.Core`: sem UI. `EditableDocument` (documento editável em memória), `PdfOperations`
    (remover, inserir em branco, inserir de outro PDF) e `PdfRenderer` (abrir e renderizar com o PDFium);
  - `tests/Folio.Core.Tests`: testes xUnit do Core.
- Exibição de PDF: **PDFium chamado direto por `DllImport`** (`PdfiumNative.cs`). O pacote `Docnet.Core`
  é usado apenas para trazer o `pdfium.dll`. **Não use o `DocLib`/`IDocReader` do Docnet**: ao fechar um
  documento ele derrubava o processo com `AccessViolationException` em `FPDF_ExitFormFillEnvironment`
  (5 a 18 de cada 20 execuções da suíte), e a causa dentro do Docnet nunca foi isolada.
- Manipulação de páginas em memória: **PDFsharp fixado em `6.2.4` (MIT)** (confirmado pelo usuário na #1;
  o `pdfium.dll` do Docnet.Core 2.6.0 não exporta `FPDF_MovePages`). **Não atualize** para
  6.5.0 ou 7.x: a partir da 6.5.0 a licença é AGPL-3.0 e a biblioteca falha em tempo de
  execução com `PdfSharpLicenseException`.
- Evitar bibliotecas AGPL (ex.: iText) sem decisão explícita do usuário.

### Comandos

O .NET SDK pode não estar no PATH da sessão; se preciso, use `$env:PATH += ";C:\Program Files\dotnet"`.

```powershell
dotnet build Folio.sln
dotnet test Folio.sln
dotnet run --project src/Folio.App -- caminho\arquivo.pdf
```

### Armadilhas conhecidas

- **PDFium só na thread dedicada.** Toda chamada nativa passa por `PdfiumThread.Run(...)`. O PDFium não é
  thread-safe, e abrir/fechar documentos em threads diferentes corrompia memória.
- **O buffer do PDF precisa ficar fixo** enquanto o documento estiver aberto: é alocado com
  `GC.AllocateUninitializedArray(..., pinned: true)`. Não troque por `File.ReadAllBytes`.
- **O resumo do `dotnet test` engana quando o processo de testes cai.** Uma execução abortada ainda imprime
  "Aprovado: N". Procure por "anulada", "AccessViolation" ou "Fatal error" na saída completa antes de
  concluir que passou. Para provar estabilidade, rode a suíte várias vezes (ex.: 30) e conte as quedas.
- **Verificação visual da interface:** abra o app com um PDF, traga a janela para frente e capture a tela
  (`Graphics.CopyFromScreen` com o processo marcado como DPI-aware). Teclas via `SendKeys`; cliques via
  `mouse_event`. Esta máquina usa escala de 200%: os pixels da captura são o dobro das unidades do WPF.
- **Limitações conhecidas:** a lista de páginas não é virtualizada (3000 páginas usam ~360 MB ao abrir e chegam
  a ~680 MB navegando); PDFs protegidos por senha ainda não abrem (mostra mensagem clara).

### Atalhos

Ctrl+O abrir · Ctrl++ / Ctrl+- zoom · Ctrl+0 tamanho real · Ctrl+9 ajustar largura · Ctrl+roda do mouse zoom ·
Home/End primeira/última página · PageUp/PageDown rolar · arrastar um PDF para a janela abre.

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
