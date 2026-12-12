## O que muda

<!-- Uma ou duas frases. Uma issue por PR. -->

Closes #

## Tipo

- [ ] Correção
- [ ] Funcionalidade
- [ ] Refatoração (sem mudar comportamento)
- [ ] Documentação

## Como foi testado

- [ ] `dotnet build Quillio.sln` e `dotnet test Quillio.sln` passam
- [ ] Testes novos ou ajustados para o comportamento alterado
- [ ] Se mexeu no PDFium: a suíte foi rodada várias vezes, sem "anulada", "AccessViolation" ou "Fatal error"
- [ ] Se mudou a interface: capturas de tela antes e depois abaixo

## Checklist

- [ ] Segui o `AGENTS.md` (armadilhas conhecidas e princípios de arquitetura)
- [ ] Atualizei `AGENTS.md`, `README.md` ou `.agents/memory/` se a mudança altera algo descrito lá
- [ ] Nenhuma dependência nova com licença incompatível com a MIT; se adicionei uma, ela está no `THIRD-PARTY-NOTICES.md`
- [ ] Nenhum PDF com dados pessoais no PR
