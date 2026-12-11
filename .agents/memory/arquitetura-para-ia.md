---
name: arquitetura-para-ia
description: Por que o Folio mantém arquitetura simples (2 camadas, sem DI/Clean Architecture) pensando em desenvolvimento por IA
type: feedback
---

Em 2026-12-11 o usuário pediu uma análise da arquitetura do ponto de vista de desenvolvimento feito por IA e
aprovou registrar as boas práticas resultantes (estão na seção "Arquitetura e boas práticas" do `AGENTS.md`).
Conclusão: manter **duas camadas** (Core sem UI + App WPF/MVVM sem bibliotecas), **sem** Clean Architecture,
**sem** contêiner de DI e **sem** interfaces de uma implementação só.

**Por quê:** padrões conhecidos (MVVM, nomes convencionais) ajudam o modelo, que já os viu muitas vezes; já
camadas de repasse, interfaces com uma implementação e mapeadores fazem cada funcionalidade tocar mais arquivos,
gastam contexto e criam lugares para esquecer uma mudança (ex.: registro no contêiner, que só falha em execução).
O que mais ajuda a IA é localidade, testes (são o "olho" do agente) e documentação do porquê fiel ao código.
Pontos fracos encontrados viraram as issues #41 (layout/zoom do `MainViewModel` sem teste), #42
(quatro caminhos em `ApplyDocumentChange`) e #43 (operação de página repetida em sync/async e em camada de
repasse — concluída: `PdfOperations` movida para `PdfSharpEditor` e `EditableDocument` só com operações `...Async`).
Relatório completo: https://claude.ai/artifact/38Q9noqXZRDjNLbw5hnNWb (feito antes do PR #40; o PR #40 já criou
`IPdfEditor` e os testes do app).

**Como aplicar:** não proponha camadas, contêiner de DI ou interfaces novas sem duas implementações reais ou uma
fronteira de teste. Ao concluir #42, atualize a tabela "Onde mexer" do `AGENTS.md`. A #41 está feita:
os cálculos de zoom e rolagem foram para `PageLayout`, testado sem janela.

Relacionado: [[motor-de-edicao]], [[regras-em-agents-md]], [[abrir-como-software-livre]].
