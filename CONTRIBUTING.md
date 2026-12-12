# Como contribuir com o Quillio

Obrigado pelo interesse! O Quillio é um visualizador e editor de PDF para Windows, inspirado no Pré-visualização
(Preview) do macOS. Contribuições de pessoas e de agentes de IA são bem-vindas, desde que sigam as regras abaixo.

Ao participar, você concorda com o [Código de Conduta](CODE_OF_CONDUCT.md).

## Antes de começar

1. Leia o [`AGENTS.md`](AGENTS.md). Ele é a fonte única das regras técnicas do projeto, para pessoas e agentes:
   stack, armadilhas conhecidas, onde mexer para cada tipo de mudança e princípios de arquitetura.
2. Veja o [roteiro na issue #37](https://github.com/mayllonveras/folio/issues/37) e escolha uma issue aberta.
   As marcadas com `good first issue` são um bom começo.
3. Comente na issue que vai trabalhar nela, para ninguém fazer o mesmo em paralelo. Para algo que ainda não tem
   issue, abra uma antes e espere uma resposta: assim ninguém perde tempo com uma mudança que não seria aceita.

## Preparar o ambiente

Requer Windows e o [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/mayllonveras/folio.git
cd quillio
dotnet build Quillio.sln
dotnet test Quillio.sln
dotnet run --project src/Quillio.App -- caminho\arquivo.pdf
```

Se mexer no caminho nativo (PDFium), rode a suíte várias vezes e procure por "anulada", "AccessViolation" ou
"Fatal error" na saída: o resumo do `dotnet test` pode dizer "Aprovado" mesmo quando o processo caiu (detalhes no
`AGENTS.md`).

## Como enviar uma mudança

- **Um PR por issue**, pequeno, com `Closes #N` na descrição.
- **Refatoração e mudança de comportamento em PRs separados.**
- **Toda mudança de comportamento vem com teste** em `tests/Quillio.Core.Tests` ou `tests/Quillio.App.Tests`.
  Para mudanças visuais, anexe uma captura de tela antes e depois.
- **Mantenha a documentação fiel ao código:** se a mudança altera algo descrito no `AGENTS.md`, no `README.md`
  ou em `.agents/memory/`, atualize no mesmo PR.
- Preencha o modelo de PR, inclusive como você testou.

## Estilo

- Código, identificadores e mensagens de commit podem ficar em inglês ou português.
- Comentários e textos para o usuário ficam em **português do Brasil**, com acentuação correta.
- Siga os padrões já usados no código: MVVM sem bibliotecas, duas camadas (`Quillio.Core` sem interface gráfica e
  `Quillio.App` em WPF), sem contêiner de injeção de dependência. Os motivos estão no `AGENTS.md`.

## Dependências e licenças

O Quillio é distribuído sob a [licença MIT](LICENSE). Por isso:

- Não acrescente dependências com licença AGPL, GPL ou que exijam pagamento (por exemplo, iText ou PDFsharp 6.5
  em diante). Prefira MIT, BSD ou Apache-2.0.
- Não atualize o PDFsharp além da 6.2.x (a partir da 6.5.0 a licença é AGPL-3.0).
- Toda dependência nova distribuída com o app entra no [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
- Ao enviar uma contribuição, você concorda em licenciá-la sob a mesma licença MIT do projeto.

## Usando agentes de IA

Pode usar. Os agentes (Claude Code, Codex, Cursor, Antigravity e outros) devem ler o `AGENTS.md`; o `CLAUDE.md`
só aponta para ele. Você continua responsável pelo que enviar: revise o código gerado, rode os testes e confirme
que nada foi copiado de fonte com licença incompatível.

## PDFs e privacidade

Nunca anexe a issues, PRs ou testes PDFs com dados pessoais. Os testes geram os próprios PDFs. Para reproduzir um
problema, prefira um PDF público ou um PDF gerado que mostre o mesmo comportamento.

## Falhas de segurança

Não abra issue pública para falhas de segurança. Veja o [`SECURITY.md`](SECURITY.md).
