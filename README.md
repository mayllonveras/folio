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
