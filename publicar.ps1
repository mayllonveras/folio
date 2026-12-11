<#
.SYNOPSIS
    Gera o Folio.exe da versão mais recente da main, pronto para rodar.

.DESCRIPTION
    1. Confere se o git e o .NET 8 SDK estão instalados.
    2. Baixa a main do GitHub (git fetch). Se for seguro, atualiza também a sua main local.
    3. Compila a main numa cópia temporária (git worktree), sem tocar nas suas alterações.
    4. Publica um executável único, autocontido (não precisa do .NET instalado para rodar), em
       publish\Folio.exe, na raiz do repositório.

    Com -Local, compila a pasta como ela está agora (com as suas alterações), sem baixar nada.

.EXAMPLE
    .\publicar.ps1
    .\publicar.ps1 -Local
    .\publicar.ps1 -Abrir
#>
param(
    # Compila a cópia de trabalho atual em vez da main do GitHub.
    [switch]$Local,
    # Abre o Folio ao terminar.
    [switch]$Abrir
)

# 'Continue' e não 'Stop': no Windows PowerShell 5.1, o git escreve progresso no stderr e, com 'Stop', isso
# vira erro. O resultado de cada comando externo é conferido em $LASTEXITCODE.
$ErrorActionPreference = 'Continue'

function Escrever-Passo([string]$texto) { Write-Host "`n==> $texto" -ForegroundColor Cyan }
function Falhar([string]$texto) {
    Write-Host "`nERRO: $texto" -ForegroundColor Red
    exit 1
}

# O script fica na raiz do repositório.
$repo = $PSScriptRoot
Set-Location $repo

# --- 1. Ferramentas ---------------------------------------------------------------------------------
Escrever-Passo 'Conferindo as ferramentas'

# O instalador do .NET nem sempre põe o dotnet no PATH da sessão aberta antes da instalação.
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    $dotnetPadrao = Join-Path $env:ProgramFiles 'dotnet'
    if (Test-Path (Join-Path $dotnetPadrao 'dotnet.exe')) { $env:PATH += ";$dotnetPadrao" }
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Falhar ("O .NET SDK não está instalado. Instale o .NET 8 SDK (x64) em " +
            "https://dotnet.microsoft.com/download/dotnet/8.0 e rode o script de novo.")
}
$sdks = & dotnet --list-sdks
if (-not ($sdks | Where-Object { $_ -match '^(\d+)\.' -and [int]$Matches[1] -ge 8 })) {
    Falhar ("Nenhum .NET SDK 8 ou mais novo foi encontrado (achei: $($sdks -join ', ')). " +
            "Instale o .NET 8 SDK (x64) em https://dotnet.microsoft.com/download/dotnet/8.0.")
}
Write-Host "  .NET SDK: $(($sdks | Select-Object -Last 1))"

if (-not $Local -and -not (Get-Command git -ErrorAction SilentlyContinue)) {
    Falhar 'O git não está instalado. Instale em https://git-scm.com/download/win ou use -Local.'
}

# --- 2. Código-fonte -------------------------------------------------------------------------------
$temporaria = $null
if ($Local) {
    Escrever-Passo 'Usando a pasta como está (-Local), com as alterações locais'
    $fonte = $repo
    $versao = 'local'
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $versao = "local, baseada em $(git rev-parse --short HEAD)"
    }
} else {
    Escrever-Passo 'Baixando a main do GitHub'
    git fetch origin main
    if ($LASTEXITCODE -ne 0) { Falhar 'Não consegui baixar a main (git fetch). Confira a internet e o acesso ao GitHub.' }

    # Atualiza a main local só quando dá para avançar sem mexer em nada do professor.
    $ramoAtual = git rev-parse --abbrev-ref HEAD
    $semAlteracoes = -not (git status --porcelain)
    if ($ramoAtual -eq 'main') {
        if ($semAlteracoes) {
            $antes = git rev-parse HEAD
            git merge --ff-only origin/main 2>$null | Out-Null
            if ($LASTEXITCODE -ne 0) { Write-Host '  Sua main local tem commits que não estão no GitHub; deixei como está.' -ForegroundColor Yellow }
            elseif ((git rev-parse HEAD) -ne $antes) { Write-Host '  Sua main local foi atualizada.' }
            else { Write-Host '  Sua main local já estava em dia.' }
        } else {
            Write-Host '  Há alterações não salvas na pasta; não atualizei sua main local (o .exe sai da main do GitHub).' -ForegroundColor Yellow
        }
    } elseif (git branch --list main) {
        # Fora da main, dá para avançar o ramo sem trocar de ramo nem tocar nos arquivos.
        $antes = git rev-parse main
        git fetch --quiet origin main:main
        $avancou = $LASTEXITCODE -eq 0
        if ($avancou -and (git rev-parse main) -ne $antes) { Write-Host "  Sua main local foi atualizada (você continua no ramo $ramoAtual)." }
        elseif ($avancou) { Write-Host '  Sua main local já estava em dia.' }
        else { Write-Host '  Sua main local tem commits que não estão no GitHub; deixei como está.' -ForegroundColor Yellow }
    }

    # Compila numa cópia separada, para não depender do que está aberto ou alterado na pasta.
    $temporaria = Join-Path ([IO.Path]::GetTempPath()) ("folio-publicar-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    git worktree add --quiet --detach $temporaria origin/main
    if ($LASTEXITCODE -ne 0) { Falhar 'Não consegui criar a cópia temporária (git worktree).' }
    $fonte = $temporaria
    $versao = "main $(git rev-parse --short origin/main) ($(git log -1 --format=%cd --date=format:'%d/%m/%Y %H:%M' origin/main))"
}

# --- 3. Publicação ---------------------------------------------------------------------------------
$saida = Join-Path $repo 'publish'
$exe = Join-Path $saida 'Folio.exe'

try {
    # Se o Folio publicado estiver aberto, o Windows não deixa substituir o .exe.
    $aberto = Get-Process -Name Folio, Folio.App -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and ($_.Path -ieq $exe) }
    if ($aberto) { Falhar "O Folio de $saida está aberto. Feche-o e rode o script de novo." }

    Escrever-Passo "Gerando o executável ($versao)"
    # Gera ao lado de publish\ e só depois troca, para não perder o .exe anterior se a compilação falhar.
    $intermediaria = "$saida.novo"
    if (Test-Path $intermediaria) { Remove-Item $intermediaria -Recurse -Force -ErrorAction Stop }
    # Arquivo único e autocontido: roda em qualquer Windows x64, sem instalar o .NET.
    # IncludeNativeLibrariesForSelfExtract põe o pdfium.dll e as DLLs nativas do WPF dentro do .exe.
    dotnet publish (Join-Path $fonte 'src\Folio.App\Folio.App.csproj') `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -o $intermediaria
    if ($LASTEXITCODE -ne 0) { Falhar 'A compilação falhou. Veja as mensagens acima.' }

    # O projeto se chama Folio.App, então o publish gera Folio.App.exe. Um .exe de arquivo único funciona
    # com qualquer nome; Folio.exe é o nome que o professor vê e copia.
    $gerado = Join-Path $intermediaria 'Folio.App.exe'
    if (-not (Test-Path $gerado)) { Falhar "A compilação terminou, mas não encontrei $gerado." }
    Rename-Item $gerado 'Folio.exe' -ErrorAction Stop

    if (Test-Path $saida) {
        Remove-Item $saida -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path $saida) { Falhar "Não consegui substituir $saida. Feche o Folio (ou qualquer arquivo aberto dessa pasta) e rode de novo." }
    }
    Move-Item $intermediaria $saida -ErrorAction Stop
    Set-Content -Path (Join-Path $saida 'versao.txt') -Encoding UTF8 -Value @(
        "Folio gerado em $(Get-Date -Format 'dd/MM/yyyy HH:mm')",
        "Código: $versao"
    )
} finally {
    if ($temporaria) {
        Set-Location $repo
        git worktree remove --force $temporaria
    }
}

if (-not (Test-Path $exe)) { Falhar "Não encontrei $exe no fim da publicação." }
$tamanho = [math]::Round((Get-Item $exe).Length / 1MB)
Write-Host "`nPronto! $exe ($tamanho MB)" -ForegroundColor Green
Write-Host 'Pode copiar o Folio.exe para qualquer pasta ou computador com Windows x64.'

if ($Abrir) { Start-Process $exe }
