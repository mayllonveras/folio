# Quillio — instruções para agentes de IA

Este arquivo é a **fonte única de regras** do projeto, lido por qualquer agente
(Claude Code, Antigravity, Codex, Cursor etc.). Não duplique regras em
`CLAUDE.md`, `GEMINI.md` ou configurações privadas de cada ferramenta: edite aqui.

## O que é o Quillio

> **Nome (2026-12-12):** o app se chamava **Folio** e passou a se chamar **Quillio** por decisão do usuário. O
> repositório no GitHub ainda é `mayllonveras/folio` e a pasta local, `C:\folio`; não troque essas referências
> enquanto o usuário não renomear o repositório. A lista de arquivos recentes é copiada de `%LOCALAPPDATA%\Folio`
> na primeira execução (`RecentFilesStore.CopyLegacyFileIfMissing`).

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

- C# / .NET 8, **WPF** (confirmado pelo usuário). Solução `Quillio.sln`:
  - `src/Quillio.App`: interface WPF (MVVM sem bibliotecas extras). `MainViewModel` guarda o documento, o
    zoom e a página atual; `PageViewModel` renderiza a imagem e a miniatura sob demanda;
    `PageLayout` faz os cálculos de posição, zoom e rolagem (sem WPF, com testes); `PageImageRenderer` renderiza
    fora da thread da interface;
  - `src/Quillio.Core`: sem UI. `EditableDocument` (documento editável em memória; só conhece o motor pela
    interface `IPdfEditor` e expõe apenas operações de edição `...Async`), com os motores `PdfSharpEditor`,
    `PdfiumEditor` e `FallbackPdfEditor`, que tenta o primeiro e, se ele lançar `PdfEditException`, o segundo.
    O motor padrão é `EditableDocument.DefaultEditor` = PDFsharp e, como alternativa, PDFium. `PdfRenderer`
    abre e renderiza com o PDFium;
  - `tests/Quillio.Core.Tests`: testes xUnit do Core, inclusive a ida e volta com PDFs variados;
  - `tests/Quillio.App.Tests`: testes xUnit do app (`PageViewModel`, `PageLayout`, zoom/rolagem e a atualização
    incremental do `MainViewModel`).
- Exibição de PDF: **PDFium chamado direto por `DllImport`** (`PdfiumNative.cs`). O pacote `Docnet.Core`
  é usado apenas para trazer o `pdfium.dll`. **Não use o `DocLib`/`IDocReader` do Docnet**: ao fechar um
  documento ele derrubava o processo com `AccessViolationException` em `FPDF_ExitFormFillEnvironment`
  (5 a 18 de cada 20 execuções da suíte), e a causa dentro do Docnet nunca foi isolada.
- Manipulação de páginas em memória: **PDFsharp fixado em `6.2.4` (MIT)** (confirmado pelo usuário na #1;
  o `pdfium.dll` do Docnet.Core 2.6.0 não exporta `FPDF_MovePages`). **Não atualize** para
  6.5.0 ou 7.x: a partir da 6.5.0 a licença é AGPL-3.0 e a biblioteca falha em tempo de
  execução com `PdfSharpLicenseException`.
- **Por que há dois motores de edição.** Validado em 768 PDFs reais (2026-12-10): o PDFsharp não processou 2
  (recurso que ele não implementa) e o PDFium não copiou páginas de 21 (outros arquivos: não são formulários, são
  PDFs simples e antigos, sem fluxos de objetos; a causa não foi identificada), enquanto acrescentar e remover
  páginas funcionou em todos no PDFium. Em sequência, os dois cobriram 100%. Os bytes dos fluxos de imagem JPEG saem idênticos nos dois. Não troque a ordem nem
  remova o PDFium sem refazer essa validação. As falhas viram `PdfEditException` (mensagem em português);
  argumentos inválidos continuam como `ArgumentException`/`InvalidOperationException`.
- **Anotações são gravadas pelo PDFsharp, não pelo PDFium** (prova de conceito da #10, 2026-12-11): `PdfAnnotations`
  monta `/Highlight` e `/FreeText` com aparência própria (`/AP`) e a Helvetica com `WinAnsiEncoding` nos recursos.
  O `FPDFAnnot_SetAP` do PDFium grava a aparência **sem** `/Resources` (o texto fica sem fonte: o PDFium desenha, o
  Poppler não) e o `FPDFAnnot_AppendObject` não aceita `FreeText`. A WinAnsi cobre o português sem embutir fonte;
  caracteres fora dela saem como "?" na aparência, mas o texto inteiro fica em `/Contents`. Conferido no PDFium e no
  Poppler; Acrobat, Edge e Preview ainda precisam de conferência manual. Detalhes: memória
  [anotacoes-no-pdf](.agents/memory/anotacoes-no-pdf.md).
- **Licença do Quillio: MIT** (decidida pelo usuário em 2026-12-11). Evitar bibliotecas AGPL/GPL ou pagas (ex.:
  iText) sem decisão explícita do usuário. Toda dependência distribuída com o app entra no
  `THIRD-PARTY-NOTICES.md` (e o texto da licença em `licenses/`, quando for longo).

### Comandos

O .NET SDK pode não estar no PATH da sessão; se preciso, use `$env:PATH += ";C:\Program Files\dotnet"`.

```powershell
dotnet build Quillio.sln
dotnet test Quillio.sln
dotnet run --project src/Quillio.App -- caminho\arquivo.pdf
```

Para gerar o executável autocontido da `main` (arquivo único em `publish\Quillio.exe`): `publicar.ps1` na raiz
(ou duplo clique em `publicar.cmd`); `-Local` compila a cópia de trabalho. O projeto define `AssemblyName` =
`Quillio`, então o executável já sai como `Quillio.exe`. O `abrir-quillio.bat` só atualiza, compila em Release e abre o app.

### Armadilhas conhecidas

- **PDFium só na thread dedicada.** Toda chamada nativa passa por `PdfiumThread.Run(...)`. O PDFium não é
  thread-safe, e abrir/fechar documentos em threads diferentes corrompia memória.
- **O buffer do PDF precisa ficar fixo** enquanto o documento estiver aberto: é alocado com
  `GC.AllocateUninitializedArray(..., pinned: true)`. Não troque por `File.ReadAllBytes`.
- **Dentro do evento `EditableDocument.Changed` não aguarde nem bloqueie outra edição**: o evento roda com
  o semáforo de edição ainda ocupado. Para encadear outra edição a partir do tratador, apenas inicie o método
  `...Async` sem aguardá-lo de forma síncrona (ele espera o evento terminar e roda em seguida).
- **Renderizações em andamento e reindexação de páginas.** Uma renderização pede a página pelo **índice** vigente.
  Se uma edição reindexa a página enquanto há renderização em curso, a imagem que chegar seria de outra página:
  `PageViewModel.SetIndex` cancela e refaz qualquer renderização em andamento (a imagem antiga fica na tela até
  lá). Ao criar operações novas que reindexam (girar, reordenar), mantenha essa regra e os testes de
  `PageViewModelTests`.
- **Validar o motor de edição com PDFs reais, e interpretar as diferenças com cuidado.** Compare a renderização
  antes e depois de editar, mas uma diferença de pixels **não** prova que o arquivo foi alterado: em 14 de 766 PDFs
  (digitalizações da Canon e "Microsoft Print To PDF") a imagem saía diferente nos dois motores, embora os bytes
  dos JPEG fossem idênticos, e a versão regravada ficava até **mais** próxima de uma referência independente.
  Antes de concluir "perda de fidelidade", compare os bytes dos fluxos e use uma referência independente.
  Faça isso em memória, sem alterar nem versionar PDFs pessoais e sem imprimir nomes de arquivo.
- **Se o app estiver aberto, a compilação falha ao copiar `Quillio.Core.dll` para `src/Quillio.App/bin`.** Não encerre
  o app do usuário: compile os testes do app com `-o <pasta temporária>` (`dotnet build tests/Quillio.App.Tests -o ...`,
  depois `dotnet test <pasta>\Quillio.App.Tests.dll`).
- **O resumo do `dotnet test` engana quando o processo de testes cai.** Uma execução abortada ainda imprime
  "Aprovado: N". Procure por "anulada", "AccessViolation" ou "Fatal error" na saída completa antes de
  concluir que passou. Para provar estabilidade, rode a suíte várias vezes (ex.: 30) e conte as quedas.
- **Verificação visual da interface:** abra o app com um PDF, traga a janela para frente e capture a tela
  (`Graphics.CopyFromScreen` com o processo marcado como DPI-aware). Teclas via `SendKeys`; cliques via
  `mouse_event`. Esta máquina usa escala de 200%: os pixels da captura são o dobro das unidades do WPF.
- **Limitações conhecidas:** a lista de páginas não é virtualizada (3000 páginas usam ~360 MB ao abrir e chegam
  a ~680 MB navegando); PDFs protegidos por senha ainda não abrem (mostra mensagem clara); o histórico de
  desfazer/refazer por documento é limitado a 50 passos e 128 MB (`EditableDocument.DefaultMaxUndoSteps` e
  `DefaultMaxHistoryBytes`), descartando os passos mais antigos ao exceder.

### Atalhos

Ctrl+O abrir · Ctrl+W fechar aba · Ctrl+S salvar · Ctrl+Shift+S salvar como · Ctrl+P imprimir (Esc cancela) · Ctrl+Z desfazer · Ctrl+Shift+Z / Ctrl+Y refazer · Ctrl+Shift+A barra de anotação · Ctrl+Shift+C ou Alt+arrastar selecionar área · Ctrl+C copiar área selecionada como imagem · Ctrl+Shift+B inserir página em branco · Ctrl++ / Ctrl+- zoom · Ctrl+0 tamanho real · Ctrl+9 ajustar largura · Ctrl+roda do mouse zoom ·
Home/End primeira/última página · PageUp/PageDown rolar · Delete exclui anotação ou páginas selecionadas · arrastar um PDF para a janela abre.

## Arquitetura e boas práticas

A arquitetura é deliberadamente simples, porque o Quillio é desenvolvido sobretudo com agentes de IA e, no
futuro, com colaboradores humanos. Cada camada extra é mais um arquivo a ler e mais um lugar onde esquecer uma
mudança. Análise completa: memória [arquitetura-para-ia](.agents/memory/arquitetura-para-ia.md).

### Onde mexer

| Para… | Arquivos, nesta ordem | Testes |
| --- | --- | --- |
| Nova operação de página (girar, reordenar, extrair) | `IPdfEditor` → `PdfSharpEditor`, `PdfiumEditor`, `FallbackPdfEditor` → `EditableDocument` (`...Async`) → `DocumentChange.For...` (crie um novo só se `ForRemovedPages`, `ForInsertedPages` e `ForModifiedPages` não servirem) → comando no `MainViewModel` (`ReconcilePages` atualiza a lista automaticamente) | `PdfSharpEditorTests`, `EditableDocumentTests`, `RoundTripTests`, `MainViewModelEditingTests` |
| Desfazer e refazer | `DocumentChange.Invert` → `EditableDocument` (`UndoAsync`, `RedoAsync`, limites de histórico) → `MainViewModel` (`UndoCommand`, `RedoCommand`) → `MainWindow.xaml` / `MainWindow.xaml.cs` | `UndoRedoTests`, `MainViewModelUndoRedoTests` |
| Salvar, Salvar como, confirmação ao fechar/trocar | `AtomicFileWriter`, `PdfSaveException`, `EditableDocument` → `MainViewModel` → `MainWindow.xaml.cs`, `UnsavedChangesDialog` | `DocumentSaveTests`, `MainViewModelSavingTests` |
| Zoom, rolagem, páginas visíveis | `PageLayout` (cálculos: posições, página numa altura, ajuste à largura, âncora do zoom, páginas ativas), `MainViewModel` (só coordena) e `MainWindow.xaml.cs` (só o que é visual) | `PageLayoutTests`, `MainViewModelViewportTests` |
| Imagem e miniatura de uma página | `PageViewModel`, `PageImageRenderer` | `PageViewModelTests` |
| Anotações (destaque, texto) | `PdfAnnotations` (coordenadas em pontos do PDF e conversão visual) → `EditableDocument` → `TextAnnotationViewModel`, `PageViewModel`, `MainViewModel` → `MainWindow.xaml` / `MainWindow.xaml.cs` | `PdfAnnotationsTests`, `MainViewModelAnnotationTests` |
| Imprimir | `PrintLayout` (páginas, encaixe, resolução; sem WPF) → `PdfRenderer.Render(..., forPrinting: true)` → `PdfPrintPaginator` (uma página por vez) → `MainViewModel.PrintAsync` → `MainWindow.PrintAsync` (diálogo, `XpsDocumentWriter`, Esc cancela) | `PrintLayoutTests`, `MainViewModelPrintingTests`; impressão real: verificação manual |
| Abrir e renderizar PDF | `PdfRenderer`, `PdfiumNative`, `PdfiumThread` | `PdfRendererTests` (rode a suíte várias vezes) |
| Atalhos, arrastar arquivo, diálogos | `MainWindow.xaml.cs`, `MainWindow.xaml` | verificação visual |

### Princípios

- **Duas camadas, sem cerimônia.** `Quillio.Core` (sem UI) e `Quillio.App` (WPF/MVVM sem bibliotecas). Sem Clean
  Architecture, sem contêiner de injeção de dependência e sem camadas que só repassam chamadas: `new` explícito é
  rastreável por busca de texto; um contêiner só falha em tempo de execução.
- **Interface só quando se paga:** quando há duas implementações reais (`IPdfEditor`) ou quando ela isola uma
  fronteira para teste (`IPageImageProvider`). Não crie `IAlgumaCoisa` com uma única implementação.
- **Um lugar por regra.** Não duplique a mesma lógica em versões síncrona e assíncrona, nem em vários ramos de
  `if` que fazem a mesma coisa. Se precisar das duas formas, uma chama a outra.
- **Lógica que não depende de WPF fica fora da janela e tem teste.** O code-behind (`MainWindow.xaml.cs`) é só
  para o que é visual. Toda mudança de comportamento vem com teste; os testes são como o agente enxerga o que
  quebrou.
- **Responsabilidade, não tamanho.** Um arquivo longo e coeso (como `EditableDocument`) está bem. Divida quando ele
  mistura responsabilidades ligadas por flags compartilhadas (como o `MainViewModel` hoje).
- **Prefira padrões e nomes convencionais** do .NET/WPF: o modelo e qualquer colaborador já os conhecem.
- **Comentários explicam o porquê**, em português. Decisões que não dá para deduzir do código vão para a memória.
- **Refatoração e mudança de comportamento em PRs separados**, para a revisão saber o que esperar.
- **Documentação fiel ao código.** Ao mudar algo que este arquivo ou uma memória descreve, atualize-os no mesmo PR.
  Documentação errada engana mais um agente do que documentação ausente.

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
- Um PR por issue, pequeno e com `Closes #N` na descrição. Siga o roteiro da #37 para escolher a próxima.
- O projeto é software livre e aceita colaboradores: o `CONTRIBUTING.md` resume para pessoas o que este arquivo
  detalha para agentes. Mantenha os dois coerentes e use o modelo de PR em `.github/pull_request_template.md`.
- Não commite `.claude/settings.local.json`, `bin/`, `obj/`, `.vs/` ou arquivos de segredo.
- Antes de instalar ferramentas ou baixar arquivos, avise o usuário.
