<p align="center">
  <img src="docs/branding/quilio-logo-512.png" alt="Logo do Quilio" width="160">
</p>

<h1 align="center">Quilio</h1>

<p align="center">Visualizador e editor de PDF para Windows, inspirado no Pré-visualização (Preview) do macOS.</p>

## Funcionalidades

Hoje o Quilio abre e exibe PDFs, com zoom, miniaturas e navegação entre páginas.

Planejado (acompanhe nas issues):

- anotar: marcar/destacar e escrever sobre o PDF;
- inserir páginas de um PDF dentro de outro;
- inserir páginas em branco;
- remover páginas.

## Como compilar e executar

Requer o .NET 8 SDK no Windows.

```powershell
dotnet build Quilio.sln
dotnet test Quilio.sln
dotnet run --project src/Quilio.App -- caminho\arquivo.pdf
```

## Gerar o executável (Quilio.exe)

Para ter um `Quilio.exe` da versão mais recente da `main`, pronto para rodar ou copiar para outro computador,
dê dois cliques em `publicar.cmd`, na raiz do repositório (ou rode `.\publicar.ps1` no PowerShell). Precisa do
[git](https://git-scm.com/download/win) e do [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (x64).

O script baixa a `main` do GitHub, compila numa cópia temporária (sem tocar nas suas alterações locais) e gera
`publish\Quilio.exe`, um arquivo único que roda em qualquer Windows x64 sem o .NET instalado. O `publish\versao.txt`
diz de qual commit ele saiu. Opções: `-Local` compila a pasta como está, com as suas alterações; `-Abrir` abre o
Quilio ao terminar.

Para só atualizar, compilar e abrir o app durante o desenvolvimento, use o `abrir-quilio.bat`.

## Logo

Os arquivos da logo ficam em:

- `docs/branding/quilio-logo-1024.png` e `quilio-logo-512.png`: "q" verde-petróleo (#0F5257) com fundo
  transparente, para fundos claros;
- `docs/branding/quilio-logo-clara-1024.png`: o mesmo "q" em claro, para fundos escuros;
- `docs/branding/quilio-icone-1024.png`: o ícone (bloco arredondado verde-petróleo com o "q" claro);
- `src/Quilio.App/Assets/Quilio.ico`: ícone do executável e da janela (16 a 256 px). De 16 a 32 px o "q" é
  simplificado (sem a dobra, traço mais grosso) para continuar legível;
- `src/Quilio.App/Assets/Quilio.png`: logo exibida na tela inicial do app.

## Contribuir

Contribuições são bem-vindas, inclusive feitas com agentes de IA. Leia o [CONTRIBUTING.md](CONTRIBUTING.md) e o
[AGENTS.md](AGENTS.md), e veja o [roteiro na issue #37](https://github.com/mayllonveras/folio/issues/37).
Ao participar, você concorda com o [Código de Conduta](CODE_OF_CONDUCT.md). Falhas de segurança: [SECURITY.md](SECURITY.md).

## Licença

O Quilio é software livre sob a [licença MIT](LICENSE). Os componentes de terceiros (PDFium, Docnet.Core e
PDFsharp) e suas licenças estão em [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
