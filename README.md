<p align="center">
  <img src="docs/branding/folio-logo-512.png" alt="Logo do Folio" width="160">
</p>

<h1 align="center">Folio</h1>

<p align="center">Visualizador e editor de PDF para Windows, inspirado no Pré-visualização (Preview) do macOS.</p>

## Funcionalidades

Hoje o Folio abre e exibe PDFs, com zoom, miniaturas e navegação entre páginas.

Planejado (acompanhe nas issues):

- anotar: marcar/destacar e escrever sobre o PDF;
- inserir páginas de um PDF dentro de outro;
- inserir páginas em branco;
- remover páginas.

## Como compilar e executar

Requer o .NET 8 SDK no Windows.

```powershell
dotnet build Folio.sln
dotnet test Folio.sln
dotnet run --project src/Folio.App -- caminho\arquivo.pdf
```

## Logo

Os arquivos da logo ficam em:

- `docs/branding/folio-logo-1024.png` e `folio-logo-512.png`: logo com fundo transparente;
- `src/Folio.App/Assets/Folio.ico`: ícone do executável e da janela (16 a 256 px);
- `src/Folio.App/Assets/Folio.png`: logo exibida na tela inicial do app.

## Contribuir

Contribuições são bem-vindas, inclusive feitas com agentes de IA. Leia o [CONTRIBUTING.md](CONTRIBUTING.md) e o
[AGENTS.md](AGENTS.md), e veja o [roteiro na issue #37](https://github.com/mayllonveras/folio/issues/37).
Ao participar, você concorda com o [Código de Conduta](CODE_OF_CONDUCT.md). Falhas de segurança: [SECURITY.md](SECURITY.md).

## Licença

O Folio é software livre sob a [licença MIT](LICENSE). Os componentes de terceiros (PDFium, Docnet.Core e
PDFsharp) e suas licenças estão em [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
