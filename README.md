# Guardião de Recursos

Aplicativo nativo para Windows que monitora **CPU, memória RAM e disco** em tempo real e executa
uma otimização automaticamente quando cada métrica passa do limite configurado.

Interface em WPF (.NET 9), sem dependências externas: gráficos e medidores são desenhados pelo
próprio app.

![Painel do Guardião de Recursos](docs/screenshot-main.png)

---

## O que ele faz

| Métrica | Padrão | Ação automática |
|---|---|---|
| Memória RAM | 70% em uso | Reduz o *working set* dos processos grandes; opcionalmente libera a lista de standby |
| CPU | 70% de uso | Coloca os processos de maior consumo em prioridade **abaixo do normal** e restaura depois de 90 s |
| Disco | 85% ocupado | Apaga temporários antigos, limpa o `Temp` do Windows, caches de navegadores e esvazia a lixeira |

Cada regra tem **histerese** (nº de leituras consecutivas acima do limite), **tempo de espera**
entre execuções e pode ser ligada/desligada individualmente no painel.

Também disponível:

- Medidores circulares com marca do limite, gráfico dos últimos 90 segundos e ranking de processos
  por RAM/CPU.
- **Otimizar agora** (executa as três rotinas na hora), pausar a automação e encerrar/rebaixar a
  prioridade de um processo manualmente.
- **Limpeza profunda** sob demanda: temporários, relatórios de erro, caches de shaders, cache do
  Windows Update, lixeira e caches de **Opera, Edge, Chrome, Firefox, Brave e Vivaldi**.
- **Limpeza semanal automática** (uma vez a cada 7 dias), executada na próxima inicialização caso o
  PC estivesse desligado na hora marcada.
- **Widget na área de trabalho**: os três medidores em uma janela flutuante que você arrasta para
  onde quiser, com transparência ajustável e opção de ficar sempre visível.
- **Atualização automática** pelo GitHub Releases: baixa o novo executável, confere o SHA-256 e
  reinicia sozinho.
- Ícone próprio (`.ico` de 16 a 256 px) na janela, barra de tarefas e bandeja.
- Ícone na bandeja com menu: abrir painel, otimizar agora, limpeza profunda, pausar, configurações e sair.
- Início automático com o Windows, direto na bandeja (ativado por padrão).
- Reabrir o programa (atalho do Menu Iniciar) traz o painel de volta, mesmo se ele estiver oculto.
- Histórico em tela e em arquivo.

---

## Requisitos

- Windows 10 ou 11 (x64)
- [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0) — ou use a publicação
  *self-contained* descrita abaixo, que não exige runtime instalado.

## Como executar

```powershell
cd monitor-recursos
dotnet run
```

## Instalação e início com o Windows

O app já foi instalado nesta máquina em:

```
%LOCALAPPDATA%\Programs\PcGuardian\PcGuardian.exe
```

e registrado para **iniciar com o Windows**, direto na bandeja (sem abrir janela):

```
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
  PcGuardian = "…\PcGuardian.exe" --tray
```

Há também um atalho em **Menu Iniciar → Guardião de Recursos**. O executável carrega o ícone
próprio (`Assets\app.ico`, com 16 a 256 px) na janela, na barra de tarefas e na bandeja.

Para desligar o início automático, desmarque **Iniciar com o Windows** em Configurações (ou apague o
valor `PcGuardian` da chave `Run` acima). Outras opções da mesma tela:

- **Iniciar minimizado na bandeja** — a janela não aparece ao ligar o PC (o ícone fica na bandeja).
- **Minimizar para a bandeja ao fechar** — fechar a janela não encerra o monitoramento.

> O autostart é habilitado por padrão. Se você mover o executável de lugar, basta abri-lo uma vez:
> o app reescreve a entrada apontando para o novo caminho.

## Gerar o executável

Um único `.exe` que depende do runtime instalado (menor, ~1 MB):

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Um `.exe` portátil, sem depender de nada instalado (~66 MB):

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish-portable
```

O resultado fica em `bin\Release\net9.0-windows\win-x64\publish\PcGuardian.exe` (ou em
`publish-portable\PcGuardian.exe`, no caso do portátil). Também é possível criar um atalho na pasta
Inicializar ou marcar **Iniciar com o Windows** nas configurações.

## Publicação e atualizações automáticas

O repositório tem dois workflows do GitHub Actions:

- **CI** (`.github/workflows/ci.yml`) — compila em cada push na `main` e em pull requests.
- **Release** (`.github/workflows/release.yml`) — disparado ao enviar uma tag `v*`. Compila o
  executável portátil com a versão da tag e anexa o `PcGuardian.exe` à release.

Para lançar uma versão nova:

```powershell
# atualize <Version> no PcGuardian.csproj (ex.: 1.2.0)
git add -A
git commit -m "feat: ..."
git push
git tag v1.2.0
git push origin v1.2.0
```

O GitHub Actions cria a release sozinho. O app instalado consulta
`https://api.github.com/repos/cyal203/pcguardian/releases/latest` (a cada 12 horas, por padrão),
baixa o novo `PcGuardian.exe`, confere o **SHA-256** informado pela release, substitui o executável
em uso e reinicia sozinho na bandeja.

Detalhes:

- A checagem acontece 12 s após abrir e depois a cada 30 min (só consulta de fato a cada 12 h).
  Ajustável em **Configurações → Atualizações** (liga/desliga) e no `config.json`
  (`Updates.CheckIntervalHours`, de 1 a 168).
- **Verificar agora** nas configurações força a consulta e mostra o resultado.
- Se a pasta do executável não permitir escrita (ex.: `Program Files`), o app informa e você pode
  baixar manualmente na página de Releases.
- Funciona também na versão portátil: o arquivo é trocado ao lado do `.exe` atual, mantendo um
  backup `PcGuardian.exe.old` que é apagado na inicialização seguinte.
- Tags de pré-release (`v1.2.0-beta`) são ignoradas pelo `/releases/latest`.

## Autodiagnóstico

```powershell
.\PcGuardian.exe --selftest
```

Coleta três amostras e **simula** as três otimizações (sem alterar nada), gravando o relatório em
`%TEMP%\pcguardian-selftest.txt`. Útil para conferir se as leituras de hardware funcionam na sua
máquina.

Para conferir o que a limpeza profunda encontraria (sem apagar nada):

```powershell
.\PcGuardian.exe --scan-cleanup
```

O relatório fica em `%TEMP%\pcguardian-limpeza.txt` e lista o tamanho de cada categoria detectada.

---

## O que cada otimização faz de verdade

### RAM — seja realista

O Windows já gerencia memória muito bem; nenhuma ferramenta "libera" RAM fisicamente. O que o app
faz é pedir ao Windows que mova páginas dos processos para o *pagefile*/standby
(`EmptyWorkingSet`), o que **reduz o número "em uso" do Gerenciador de Tarefas** e pode aliviar
compressão de memória. Em máquinas com SSD o ganho percebido costuma ser pequeno; em máquinas com
pouca RAM e disco lento, ajuda mais.

Opcionalmente o app esvazia a **lista de standby** (`NtSetSystemInformation`), que é cache de
arquivos — isso devolve memória livre de imediato, mas o próximo acesso a arquivos fica mais lento.
Exige privilégio de administrador.

Processos do sistema e o próprio app nunca são tocados. Navegadores podem recarregar abas após a
redução — é o comportamento esperado.

### CPU

Nenhum processo é encerrado automaticamente. Os processos que passam do limite *individual*
(padrão 12%) vão para prioridade **abaixo do normal** e voltam à prioridade original após o tempo
configurado (padrão 90 s) ou quando o app fecha. O processo em primeiro plano é ignorado.

### Disco

- Apaga apenas **arquivos** (nunca pastas) em `%TEMP%` e, com admin, em `C:\Windows\Temp`.
- Respeita a **idade mínima** (padrão 24 h), então arquivos em uso/recém-criados ficam intactos.
- Não segue *junctions*/symlinks e ignora erros de permissão.
- Inclui os **caches dos navegadores** (pode ser desligado nas configurações). Se o navegador estiver
  aberto, o cache dele é adiado.
- Esvazia a lixeira sem confirmação — por isso a rotina só roda acima do limite e com tempo de
  espera entre execuções.

### Limpeza profunda

O botão **Limpeza profunda…** (no cabeçalho, na bandeja ou pelo atalho com `--cleanup`) abre uma tela
com todas as categorias, tamanho medido e seleção individual. Antes de limpar, o app mede tudo sem
apagar nada.

Categorias incluídas:

| Grupo | O que entra |
|---|---|
| Navegadores | Cache de páginas, cache de código, GPU/Dawn, service worker e cache de mídia de **Opera, Opera GX, Edge, Chrome, Brave, Vivaldi e Firefox** (por perfil) |
| Temporários e caches | `%TEMP%`, relatórios do Windows Error Reporting, despejos de falhas (`CrashDumps`), caches de shaders (DirectX/NVIDIA/AMD/Intel) |
| Sistema | `C:\Windows\Temp`, relatórios de erro do sistema, cache do Windows Update/Delivery Optimization e lixeira |

Garantias de segurança:

- **Nunca** apaga cookies, senhas, favoritos, histórico, extensões ou perfis dos navegadores —
  somente subpastas de cache.
- Mantém arquivos em uso (o Windows não deixa apagar) e informa quantos foram preservados.
- Se o navegador estiver aberto, a categoria fica marcada como **em uso** e não é limpa naquele
  momento; feche o navegador e clique em **Atualizar tamanhos**.
- Categorias que exigem administrador aparecem com o selo **admin**. Sem elevação ficam desabilitadas;
  use **Reiniciar como administrador** (na própria tela ou no rodapé do painel).
- A limpeza profunda não segue *junctions*/symlinks e nunca toca na pasta de extração do próprio app
  (importante na versão portátil, que roda de `%TEMP%`).

### Limpeza semanal automática

A limpeza profunda também pode rodar **sozinha, uma vez por semana** (ativada por padrão em
**Configurações → Limpeza semanal**).

- A cada 5 minutos o app confere se o intervalo de 7 dias já venceu. Se venceu, executa a limpeza
  completa em segundo plano e registra o resultado no histórico.
- A data da última execução fica salva em `config.json` (UTC). Se o computador estiver **desligado**
  na hora marcada, a limpeza acontece na **próxima inicialização** — e só uma vez, não uma para cada
  semana perdida.
- O intervalo é contado a partir do **término** da última limpeza (de 1 a 30 dias, ajustável).
- Usa a mesma lista de categorias e as mesmas proteções da tela manual: respeita a idade mínima,
  não limpa cache de navegador aberto, ignora arquivos em uso e não segue *junctions*.
- Sem administrador, as categorias do sistema ficam de fora automaticamente (sem erro).
- A lixeira entra ou não na rotina automática conforme a opção **Incluir a lixeira**.
- A primeira limpeza automática acontece 7 dias após a ativação (a contagem recomeça ao ligar a
  opção), para não apagar nada no meio do trabalho. O painel de configurações mostra
  **última / próxima** execução e o resumo do que foi feito.

### Widget na área de trabalho

O botão **Widget** (no cabeçalho), o menu da bandeja ou as **Configurações** mostram uma janela
flutuante compacta com os três medidores, sobre a área de trabalho.

- **Mover**: arraste o widget com o botão esquerdo em qualquer ponto (menos no controle de
  transparência). A posição fica salva e é restaurada ao abrir o programa.
- **Transparência**: use o controle **Opacidade** na base do widget, a barra nas configurações ou
  **Ctrl + roda do mouse** sobre ele (20% a 100%). O valor fica salvo.
- **Sempre visível**: o botão **fixar** alterna entre ficar sobre as outras janelas (padrão) ou no
  nível normal. O estado é lembrado.
- **Duplo clique** abre o painel principal; **✕** oculta o widget (reabra pelo botão, pela bandeja ou
  nas configurações).
- O widget não aparece no Alt+Tab nem na barra de tarefas, e continua atualizando mesmo com o painel
  principal oculto na bandeja.
- Os medidores usam os mesmos limites das regras: ficam vermelhos ao passar do limite configurado.

---

## Privilégios de administrador

Sem elevação o app funciona por completo, exceto:

- liberar a lista de standby → mostra "requer administrador";
- limpar `C:\Windows\Temp` → só o que o usuário tem permissão;
- categorias do sistema na limpeza profunda (`Temp` do Windows, relatórios do sistema, Windows Update)
  → ficam desabilitadas com o selo **admin**.

Use o botão **Reiniciar como administrador** no rodapé (UAC) — ou o mesmo botão na tela de limpeza
profunda, que reabre o app já nessa tela. O app inicia como usuário comum por padrão — nada é elevado
silenciosamente.

---

## Onde ficam os arquivos

```
%APPDATA%\PcGuardian\config.json     configuração
%APPDATA%\PcGuardian\atividade.log   histórico das otimizações (rotaciona em 2 MB)
%LOCALAPPDATA%\Programs\PcGuardian\  programa instalado
Assets\app.ico                       ícone do projeto (embutido no .exe)
```

Apagar os arquivos de `%APPDATA%\PcGuardian` restaura o app ao padrão. A configuração é validada e
limitada a faixas seguras mesmo se editada à mão.

---

## Limitações conhecidas

- Não monitora GPU, temperatura ou rede (a arquitetura permite adicionar novas métricas).
- "Limpeza de RAM" é alívio temporário, não ganho permanente — o texto acima explica o porquê.
- A primeira leitura de CPU pode aparecer como 0% por um instante (precisa de duas amostras).
- Balloon tips da bandeja dependem das notificações do Windows estarem ativas.

## Estrutura do projeto

```
Core/
  AppConfig.cs        regras e limites (JSON)
  ConfigStore.cs      persistência + início com o Windows
  NativeMethods.cs    P/Invoke (memória, CPU, working set, standby, lixeira, tema escuro)
  SystemMonitor.cs    coleta de CPU/RAM/disco/processos
  Optimizer.cs        rotinas de otimização e proteções
  FileCleaner.cs      varredura/remoção segura de arquivos (idade, links, arquivos em uso)
  CleanupTarget.cs    catálogo de categorias da limpeza profunda
  DeepCleaner.cs      medição e execução da limpeza por categoria
  MonitorEngine.cs    laço de monitoramento, histerese, cooldown e eventos
  ActionLogger.cs     log em arquivo
  SelfTest.cs         autodiagnóstico (--selftest, --scan-cleanup)
Controls/
  RingGauge.cs        medidor circular desenhado em WPF
  HistoryChart.cs     gráfico de linhas das três métricas
Ui/
  TrayIcon.cs         ícone e menu da bandeja
  ViewModels.cs       linhas de processo, histórico e limpeza
MainWindow.xaml(.cs)  painel principal
WidgetWindow.xaml(.cs) widget flutuante com os medidores
SettingsWindow.xaml   configurações
DeepCleanWindow.xaml  tela de limpeza profunda
```

## Licença

MIT — veja [LICENSE](LICENSE). Você pode usar, modificar e compartilhar, mantendo o aviso de
copyright.
