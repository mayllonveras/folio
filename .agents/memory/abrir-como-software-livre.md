---
name: abrir-como-software-livre
description: O usuário quer abrir o Folio para colaboração externa como software livre; o que já existe e o que falta
type: project
---

Em 2026-12-11 o usuário disse que quer, no futuro, abrir o repositório para colaboração de outras pessoas, como
software livre. O repositório já é **público** no GitHub, mas ainda não tem `LICENSE` (sem licença, ninguém pode
legalmente reutilizar o código), `CONTRIBUTING.md`, código de conduta, `SECURITY.md`, modelos de issue e PR nem CI.
A licença e os avisos de terceiros estão na #34; a CI, na #33.

**Por quê:** colaboradores externos (humanos ou com seus próprios agentes) precisam de regras escritas para
contribuir sem depender de conversa com o dono.
**Como aplicar:** a escolha da licença é do usuário (as dependências PDFium, Docnet.Core e PDFsharp 6.2.4 são
permissivas; evite AGPL nas dependências, ver [[stack-proposta]]). O `AGENTS.md` já serve de guia para agentes
de colaboradores; mantenha-o em português e coerente com o `CONTRIBUTING.md` quando ele existir.

Relacionado: [[arquitetura-para-ia]], [[roteiro-nas-issues]].
