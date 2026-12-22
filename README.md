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
| CPU | 70% de uso | Coloca os processos de maior consumo em prioridade **abaixo do normal**, aplica **modo eficiência (EcoQoS)** e restaura depois de 90 s |
| Disco | 85% ocupado | Apaga temporários antigos, limpa o `Temp` do Windows, caches de navegadores e esvazia a lixeira |

Cada regra tem **histerese** (nº de leituras consecutivas acima do limite), **tempo de espera**
entre execuções e pode ser ligada/desligada individualmente no painel.

Também disponível:

- Medidores circulares com marca do limite, gráfico dos últimos 90 segundos e ranking de processos
  por RAM/CPU. O ranking **pausa enquanto o painel está na bandeja** (ninguém o vê): CPU, RAM e
  disco continuam sendo medidos a cada amostra, e a lista volta a atualizar assim que o painel abre.
- **Otimizar agora** (RAM+CPU+disco), **Boost (RAM+CPU)** rápido, pausar a automação e, na lista de
  processos, reduzir prioridade, **congelar/descongelar** ou encerrar um processo manualmente.
- **Ferramentas rápidas** (menu no painel): limpeza profunda, verificação de lentidão, inicialização,
  arquivos grandes, apps pr�-instalados (bloatware), cache DNS, renovar IP e redefinir rede (avançado).
- **Limpeza profunda** sob demanda: temporários, relatórios de erro, caches de shaders, miniaturas,
  cache de Internet, cache da Microsoft Store, caches de **Discord/Slack/Teams**, cache do Windows
  Update, despejos de memória, logs de manutenção, cache DNS, lixeira e caches de **Opera, Edge,
  Chrome, Firefox, Brave e Vivaldi**.
- **Verificação de lentidão** (somente leitura): analisa os itens de inicialização (destino, assinatura
  e impacto), CPU/RAM e processos no momento, espaço e tipo do disco (SSD ou HDD), plano de energia,
  reinício pendente e temporários/caches — com veredito e atalhos para resolver.
- **Gerenciador de inicialização**: mostra tudo o que abre com o Windows, com análise de impacto
  (**Pesado**, **Atualizador**, **Manter ativo**, **Quebrado** ou **Normal**), destino e assinatura, e
  permite **desativar e reativar** programas sem apagar nada (registro com backup + atalhos com sufixo
  `.disabled`).
- **Arquivos grandes**: analisa o perfil do usu�rio ou qualquer pasta e lista os maiores arquivos,
  com op��o de enviar para a Lixeira ou pular a pasta do pr�prio app.
- **Apps pr�-instalados (bloatware)**: lista apps Appx remov�veis (Microsoft/pr�-instalados) e permite
  desinstalar os selecionados. Antes da remo��o pode criar um **ponto de restaura��o** do Windows
  (recomendado) e tamb�m remover o pacote provisionado para novos usu�rios. Nada � removido sem confirma��o.

- **Widget na área de trabalho**: recolhido num canto do monitor (só CPU, RAM e disco) ou expandido
  com os três medidores; arraste para onde quiser, com transparência ajustável e opção de ficar
  sempre visível. Pode **recolher automaticamente** no canto ao tirar o mouse. Modo e posição ficam salvos.
- **Atualização automática** pelo GitHub Releases: baixa o novo executável, confere o SHA-256 e
  reinicia sozinho.
- **Backup e volta de versão**: antes de cada atualização o app guarda o executável atual; a tela
  **Versões e backup** restaura qualquer cópia e fixa a versão escolhida para não ser atualizada de volta.
- **Notas de atualização** mostradas ao abrir depois de cada atualização (e reabríveis na bandeja,
  nas configurações ou com `--notes`), com o que mudou e por quê.
- Ícone próprio (`.ico` de 16 a 256 px) na janela, barra de tarefas e bandeja.
- Ícone na bandeja com menu: abrir painel, otimizar agora, limpeza profunda, inicialização do
  Windows, verificar lentidão, arquivos grandes, limpar cache DNS, novidades da versão, pausar,
  configurações e sair.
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

### Notas de atualização

Depois de atualizar, o Guardião abre uma janela com **o que mudou** — as notas vêm do texto da
release publicada no GitHub e ficam guardadas em `%APPDATA%\PcGuardian\novidades.json`.

- A janela abre automaticamente **uma vez** após cada atualização.
- Pode ser reaberta em **Bandeja → Novidades da versão…**, em **Configurações → Ferramentas** ou com
  `--notes`.
- Sem notas salvas (instalação manual, por exemplo), o app busca as notas da tag `vX.Y.Z` no GitHub;
  sem internet, mostra a mensagem e o link das Releases.
- O texto aceita Markdown simples: títulos, listas, negrito, `código`, citações e links.

### Versões e backup

Antes de trocar o executável (atualização automática ou manual), o Guardião guarda uma cópia da
versão em uso em `%APPDATA%\PcGuardian\backups`. A tela **Versões e backup** (bandeja,
**Configurações → Ferramentas** ou `--versions`) mostra as cópias com data e tamanho.

- **Restaurar** troca o programa de volta, reinicia e **fixa a versão**: as verificações automáticas
  ficam pausadas até você clicar em **Retomar** nas configurações. Sem isso, a atualização automática
  desfaria a escolha em minutos.
- Restaurar também guarda a versão que estava em uso — voltar atrás é sempre reversível.
- São mantidas as **6 cópias mais recentes**; as mais antigas saem primeiro. Todas as versões
  continuam disponíveis no GitHub Releases, com o executável original e o SHA-256.
- O backup é do programa, não da configuração: `config.json`, histórico e limpezas continuam intactos
  ao trocar de versão.

## Como as melhorias entram (pesquisa contínua)

O projeto mantém uma rotina de pesquisa periódica por melhorias e correções:

- roda toda **segunda-feira**; se o PC estiver desligado nesse dia, a pesquisa é feita na
  **primeira vez que ele for ligado naquela semana**;
- são acompanhadas fontes oficiais (Microsoft Learn e documentação do Windows) e projetos de
  referência (BleachBit, CCleaner, Microsoft PC Manager, Process Lasso);
- só entra o que for **documentado**, **reversível** e **mensurável** — nada de “tweaks” de registro
  sem respaldo, desativação de serviços ou limpeza destrutiva;
- cada mudança precisa compilar sem avisos e passar no `--selftest` e no `--scan-cleanup`;
- **antes de publicar**, a rotina cria um backup da versão em uso e confirma que a release anterior
  continua publicada; nenhuma tag ou release antiga é apagada;
- o resultado vai para as notas da release, que o app mostra na próxima atualização.

## Atalhos de linha de comando

| Argumento | Efeito |
|---|---|
| `--show` | Abre o painel principal (mesmo com o app já em execução) |
| `--tray` | Inicia oculto na bandeja |
| `--cleanup` | Abre a limpeza profunda |
| `--startup` | Abre o gerenciador de inicialização |
| `--diagnose` | Abre a verificação de lentidão (somente leitura) |
| `--largefiles` | Abre a análise de arquivos grandes |
| `--bloatware` | Abre a lista de apps pré-instalados (bloatware) |
| `--dns` | Limpa o cache DNS e mostra o resultado |
| `--notes` | Abre as notas da versão instalada |
| `--versions` | Abre a tela de versões e backup |
| `--updated` | Usado pelo atualizador após reiniciar; mostra o aviso e as notas da versão |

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
Exige privilégio de administrador; o privilégio é habilitado só durante a chamada e devolvido ao
estado anterior em seguida.

Processos do sistema e o próprio app nunca são tocados. Navegadores podem recarregar abas após a
redução — é o comportamento esperado.

### CPU

Nenhum processo é encerrado automaticamente. Os processos que passam do limite *individual*
(padrão 12%) vão para prioridade **abaixo do normal** e voltam à prioridade original após o tempo
configurado (padrão 90 s) ou quando o app fecha. O processo em primeiro plano é ignorado.

Junto com a prioridade, o app aplica o **modo eficiência do Windows** (`EcoQoS`, via
`SetProcessInformation`): o processo continua rodando normalmente, mas o escalonador prefere núcleos
de baixo consumo e reduz a frequência. É o mesmo recurso do “Efficiency Mode” do Gerenciador de
Tarefas do Windows 11, e pode ser desligado nas configurações. Em versões antigas do Windows a chamada
pode ser recusada sem prejuízo — a prioridade continua sendo reduzida.

### Disco

- Apaga apenas **arquivos** (nunca pastas) em `%TEMP%` e, com admin, em `C:\Windows\Temp`.
- Respeita a **idade mínima** (padrão 24 h), então arquivos em uso/recém-criados ficam intactos.
- Não segue *junctions*/symlinks e ignora erros de permissão.
- Inclui os **caches dos navegadores** (pode ser desligado nas configurações). Se o navegador estiver
  aberto, o cache dele é adiado.
- Esvazia a lixeira sem confirmação — por isso a rotina só roda acima do limite e com tempo de
  espera entre execuções. Se a lixeira já estiver vazia, isso é reconhecido como normal (o Windows
  devolve `E_UNEXPECTED`), em vez de aparecer como falha.

### Limpeza profunda

O botão **Limpeza profunda…** (no cabeçalho, na bandeja ou pelo atalho com `--cleanup`) abre uma tela
com todas as categorias, tamanho medido e seleção individual. Antes de limpar, o app mede tudo sem
apagar nada.

Categorias incluídas:

| Grupo | O que entra |
|---|---|
| Navegadores | Cache de páginas, cache de código, GPU/Dawn, service worker e cache de mídia de **Opera, Opera GX, Edge, Chrome, Brave, Vivaldi e Firefox** (por perfil) |
| Aplicativos | Cache de páginas/código de **Discord, Slack e Microsoft Teams (clássico)** — conversas, arquivos e login ficam intactos |
| Temporários e caches | `%TEMP%`, relatórios do Windows Error Reporting, despejos de falhas (`CrashDumps`), caches de shaders (DirectX/NVIDIA/AMD/Intel), **miniaturas** (`thumbcache`), **INetCache**, cache de **área de trabalho remota** e cache da **Microsoft Store** |
| Sistema | `C:\Windows\Temp`, relatórios de erro do sistema, cache do Windows Update/Delivery Optimization, **minidespejos** (`Minidump`/`MEMORY.DMP`), **logs de CBS/DISM**, **cache DNS** e lixeira |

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
  não limpa cache de navegador aberto, ignora arquivos em uso e não segue *junctions*. O **cache DNS**
  fica de fora da rotina automática (só faz sentido sob demanda).
- Sem administrador, as categorias do sistema ficam de fora automaticamente (sem erro).
- A lixeira entra ou não na rotina automática conforme a opção **Incluir a lixeira**.
- A primeira limpeza automática acontece 7 dias após a ativação (a contagem recomeça ao ligar a
  opção), para não apagar nada no meio do trabalho. O painel de configurações mostra
  **última / próxima** execução e o resumo do que foi feito.

### Verificação de lentidão

O botão **Verificar lentidão** (no cabeçalho do painel, em **Configurações → Ferramentas**, na bandeja
ou com `--diagnose`) lê o estado atual do computador e aponta o que pode estar pesando:

- **Inicialização** — itens ativos, quantos são pesados, atualizadores ou estão quebrados;
- **CPU e memória** — uso no momento e os processos que mais consomem (duas amostras em ~1 s);
- **Disco** — espaço livre na unidade do sistema e se é **SSD ou HDD** (consulta de penalidade de busca);
- **Energia** — plano de energia ativo; o modo **Economia de energia** limita o processador;
- **Sistema** — reinício pendente para concluir atualizações e tempo desde a última inicialização;
- **Limpeza** — tamanho de temporários, caches de navegadores, Windows Update e lixeira.

A verificação é **somente leitura**: nada é alterado, desativado ou apagado. Cada ponto vem com
gravidade (**Crítico**, **Atenção**, **Info** ou **OK**) e, quando faz sentido, um botão que abre a tela
correspondente (inicialização, limpeza profunda ou painel). Ela não avalia drivers, temperatura nem
saúde SMART do disco, e picos passageiros de CPU podem não aparecer.

### Inicialização do Windows

Em **Configurações → Ferramentas** (ou no menu da bandeja), o app lista tudo o que abre junto com o
Windows:

- valores de `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` e das chaves equivalentes de
  `HKLM` (32 e 64 bits);
- atalhos das pastas **Inicializar** do usuário e de todos os usuários;
- para cada item ativo, uma análise somente leitura mostra o destino (inclusive resolvendo atalhos
  `.lnk`), a assinatura digital e um veredito: **Pesado** (programas conhecidos por consumir CPU, RAM
  ou disco no logon), **Atualizador**, **Manter ativo** (driver, segurança, áudio ou componente do
  Windows — não desative), **Quebrado** (arquivo de destino não existe mais) ou **Normal**.

Desativar **não apaga nada**:

- no registro, o valor é movido para `HKCU\Software\PcGuardian\DisabledStartup` e volta ao lugar
  original quando você clica em **Ativar**;
- na pasta Inicializar, o atalho ganha o sufixo `.disabled` (e volta ao nome original ao reativar).

Entradas de **todos os usuários** e o próprio Guardião aparecem com um selo e não podem ser
alterados sem administrador (o Guardião é controlado em **Iniciar com o Windows**). Drivers,
antivírus e serviços de áudio em geral não usam esses mecanismos; quando aparecem na lista (por
exemplo, o ícone do áudio ou do antivírus), recebem o veredito **Manter ativo**.

### Arquivos grandes

O botão **Procurar…** em **Configurações → Ferramentas** (ou **Arquivos grandes…** na bandeja) abre
uma análise de disco:

- varre o perfil do usuário por padrão, ou qualquer pasta escolhida, e lista os arquivos acima do
  tamanho mínimo (100 MB por padrão, ajustável);
- ignora `AppData`, lixeira, `node_modules`, pastas de sistema e *junctions* — o objetivo é achar
  vídeos, backups, imagens de máquina virtual e instaladores esquecidos;
- mostra nome, tamanho, pasta e data de modificação;
- **Abrir local** seleciona o arquivo no Explorer; **Lixeira** envia para a lixeira do Windows
  (recuperável), com confirmação.

A varredura pode ser cancelada a qualquer momento e nunca apaga nada sozinha.

### Cache DNS

Em **Configurações → Ferramentas** ou **Limpar cache DNS** na bandeja, o app chama
`DnsFlushResolverCache` e esvazia o cache de nomes do Windows. É útil quando um site mudou de
endereço, depois de trocar de rede/VPN ou para resolver erros de “site não encontrado”. Não libera
espaço em disco e não mexe em configurações de rede.

### Widget na área de trabalho

O botão **Widget** (no cabeçalho), o menu da bandeja ou as **Configurações** mostram o widget
flutuante com os medidores, sobre a área de trabalho.

- **Recolhido (padrão)**: uma faixa pequena num canto do monitor com CPU, RAM e disco em miniatura.
  **Clique** na faixa para expandir; **arraste** para mudar de canto. Os números ficam vermelhos ao
  passar do limite configurado.
- **Expandido**: os três medidores grandes. O botão **–** no cabeçalho recolhe de volta ao canto mais
  próximo do monitor onde o widget está.
- **Mover**: arraste com o botão esquerdo em qualquer ponto (menos nos controles). A posição fica
  salva separadamente para cada modo e monitor, e é restaurada ao abrir o programa.
- **Transparência**: use o controle **Opacidade** na base do widget expandido, a barra nas
  configurações ou **Ctrl + roda do mouse** sobre ele (20% a 100%). O valor fica salvo.
- **Sempre visível**: o botão **fixar** alterna entre ficar sobre as outras janelas (padrão) ou no
  nível normal. O estado é lembrado.
- **Duplo clique** (expandido) abre o painel principal; **✕** oculta o widget (reabra pelo botão,
  pela bandeja ou nas configurações).
- Em **Configurações → Widget**, marque **Começar recolhido no canto** para abrir direto no modo
  compacto, ou desmarque para abrir expandido.
- O widget não aparece no Alt+Tab nem na barra de tarefas, e continua atualizando mesmo com o painel
  principal oculto na bandeja.

---

## Privilégios de administrador

Sem elevação o app funciona por completo, exceto:

- liberar a lista de standby → mostra "requer administrador";
- limpar `C:\Windows\Temp` → só o que o usuário tem permissão;
- categorias do sistema na limpeza profunda (`Temp` do Windows, relatórios do sistema, Windows Update,
  minidespejos, `MEMORY.DMP` e logs de CBS/DISM) → ficam desabilitadas com o selo **admin**;
- ativar/desativar entradas de inicialização de **todos os usuários** → aparecem como somente
  leitura.

Use o botão **Reiniciar como administrador** no rodapé (UAC) — ou o mesmo botão na tela de limpeza
profunda, que reabre o app já nessa tela. O app inicia como usuário comum por padrão — nada é elevado
silenciosamente.

---

## Onde ficam os arquivos

```
%APPDATA%\PcGuardian\config.json     configuração
%APPDATA%\PcGuardian\atividade.log   histórico das otimizações (rotaciona em 2 MB)
%APPDATA%\PcGuardian\novidades.json  notas da versão instalada
%APPDATA%\PcGuardian\backups\        cópias do executável (até 6 versões)
%LOCALAPPDATA%\Programs\PcGuardian\  programa instalado
Assets\app.ico                       ícone do projeto (embutido no .exe)
HKCU\Software\PcGuardian\DisabledStartup   programas desativados da inicialização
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
  NativeMethods.cs    P/Invoke (memória, CPU, working set, standby, EcoQoS, lixeira, DNS, energia, disco, tema escuro)
  SystemMonitor.cs    coleta de CPU/RAM/disco/processos (ranking pausado com o painel oculto)
  Optimizer.cs        rotinas de otimização e proteções
  FileCleaner.cs      varredura/remoção segura de arquivos (idade, links, arquivos em uso)
  CleanupTarget.cs    catálogo de categorias da limpeza profunda
  DeepCleaner.cs      medição e execução da limpeza por categoria
  StartupManager.cs   leitura e ativação/desativação de programas de inicialização
  StartupAnalyzer.cs  análise dos itens de inicialização (destino, assinatura, impacto)
  SlownessScanner.cs  verificação de lentidão (somente leitura)
  LargeFileScanner.cs análise de disco (maiores arquivos)
  MonitorEngine.cs    laço de monitoramento, histerese, cooldown e eventos
  UpdateService.cs    verificação/instalação de atualizações + notas da release
  ReleaseNotes.cs     armazenamento das notas de atualização
  BackupStore.cs      cópias locais das versões (backup e restauração)
  ActionLogger.cs     log em arquivo
  SelfTest.cs         autodiagnóstico (--selftest, --scan-cleanup)
Controls/
  RingGauge.cs        medidor circular desenhado em WPF
  HistoryChart.cs     gráfico de linhas das três métricas
Ui/
  TrayIcon.cs         ícone e menu da bandeja
  ViewModels.cs       linhas de processo, histórico e limpeza
  MarkdownView.cs     renderização das notas de release em WPF
MainWindow.xaml(.cs)  painel principal
WidgetWindow.xaml(.cs) widget flutuante com os medidores
SettingsWindow.xaml   configurações + ferramentas
DeepCleanWindow.xaml  tela de limpeza profunda
StartupWindow.xaml    gerenciador de inicialização com análise de impacto
DiagnosticsWindow.xaml verificação de lentidão
LargeFilesWindow.xaml análise de arquivos grandes
NotesWindow.xaml      notas da versão (o que mudou)
VersionsWindow.xaml   versões guardadas, restauração e fixação
```

## Licença

MIT — veja [LICENSE](LICENSE). Você pode usar, modificar e compartilhar, mantendo o aviso de
copyright.
