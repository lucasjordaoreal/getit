# GetIt v0.1.6

### Versão para teste no Windows x64

Extraia todo o conteúdo de `GetIt-v0.1.6-win-x64.zip` em uma pasta gravável e abra `GetIt.exe`. O aplicativo utiliza o histórico e as preferências do perfil do Windows. O executável não tem assinatura digital do editor. O pacote inclui yt-dlp. Use **Configurar automaticamente** caso faltem FFmpeg, FFprobe ou Deno.

### Fila e mídia

- Cole novos links durante a transferência, arraste itens pendentes e use **Baixar agora** para dar prioridade na próxima vaga. Pause, retome ou cancele um item sem parar os demais. Desfaça remoções com **Ctrl+Z**.
- A fila estima o tamanho quando há informações suficientes. O aplicativo verifica o espaço disponível antes de iniciar e tenta se reconectar em falhas temporárias de rede. Arquivos temporários da conversão podem exigir espaço adicional.
- Em **Configurações**, ative **Restaurar fila ao iniciar** para tentar aproveitar partes compatíveis após fechar e reabrir. O servidor, o formato e a pasta de destino influenciam a retomada.
- Além dos formatos anteriores, há MKV, WebM, M4A, AAC, Opus, capa JPG e legenda SRT. A presença da capa e das legendas depende do site. Em **Opções**, escolha o idioma, o padrão de nomes e a separação em pastas.
- Em **Ações**, personalize o nome e defina um trecho. O recorte baixa a mídia completa antes de processar o trecho localmente e omite legendas externas. O conversor em **Ferramentas** também aceita mídia do computador. A aceleração por hardware é opcional nas conversões H.264 compatíveis.

### Interface e histórico

- O histórico reúne lista por data, grade, favoritos, seleção múltipla, link original e localização de arquivos movidos. A remoção afeta somente os registros.
- **Ferramentas** reúne o modo compacto, as novas tentativas e o agendamento. Mantenha o GetIt aberto e o PC acordado. O desligamento do computador fica desmarcado por padrão e exige a conclusão da fila. Você tem 60 segundos para cancelar.
- Em **Configurações**, escolha uma cor de destaque, acompanhe o tema do Windows e exporte um diagnóstico sem endereços, cookies ou caminhos locais.

# GetIt v0.1.5

### Nova interface

- **Downloads** começa pelo campo de link. Escolha o formato logo abaixo e acompanhe o progresso no cartão de cada mídia.
- O menu lateral se adapta à largura da janela. Você pode recolhê-lo com **Esc**, inclusive durante a abertura.
- O **Histórico** mantém a pesquisa e os filtros junto da lista. O reprodutor exibe o título da mídia e o botão indica o estado sem texto rolante.
- **Configurações** organiza preferências, cookies, atualizações e ferramentas em cartões. Em janelas menores, os grupos passam para uma coluna.
- Os temas claro e escuro usam as mesmas posições e hierarquia. Para reduzir o movimento, desative **Efeitos de animação** nas configurações de acessibilidade do Windows.

### Como usar

- **Versão portátil** — baixe `GetIt-v0.1.5-win-x64.zip`, extraia a pasta inteira em um local gravável e abra `GetIt.exe`. Mantenha as bibliotecas e subpastas junto do executável.
- **Instalação ou atualização** — execute `GetIt-Setup-v0.1.5.exe`. A fila salva, o histórico e as preferências continuam no perfil do Windows.
- O pacote inclui yt-dlp 2026.12.12. Para configurar FFmpeg, FFprobe e Deno, use **Configurar automaticamente** no aviso ou selecione instalações existentes em **Configurações**. O download dessas ferramentas exige internet.
- Os executáveis não têm assinatura digital do editor. Os hashes para conferência estão no arquivo `GetIt-v0.1.5-SHA256SUMS.txt`.

### Qualidade e áudio

- Selecione uma resolução preferida de 360p a 4K ou use a melhor disponível. A fila mostra resolução, FPS, codec e estimativa de tamanho quando há dados suficientes.
- O MP4 mantém o vídeo selecionado quando o áudio está em outra resolução. Se houver falha na combinação ou na conversão para MOV, o aplicativo indica onde preservou as faixas.
- Escolha o idioma preferido, baixe legendas SRT disponíveis e inclua capa e metadados nos arquivos MP3.

### Fila e desempenho

- Em **Opções**, salve as preferências ou aplique o formato e a qualidade aos itens pendentes. É possível lembrar a última escolha usada.
- Configure de um a quatro downloads simultâneos e limite a velocidade por transferência. Pause e retome a fila na mesma sessão. A retomada parcial depende do servidor. Conversões em andamento podem terminar durante a pausa.
- Passe o mouse sobre **Pausar** para ver o progresso global, a velocidade total e a previsão de término. Arraste itens para mudar a ordem antes de baixar e use **Limpar concluídos** para manter os pendentes.
- Notificações de conclusão, progresso na barra de tarefas e opção de minimizar para a bandeja do Windows.
- O GetIt reconhece links equivalentes do YouTube e valida os limites da fila antes de salvar.

### YouTube e diagnóstico

- A análise recente de vídeos públicos pode ser reaproveitada por até cinco minutos. Links expirados podem ser renovados e falhas temporárias têm novas tentativas com espera progressiva.
- Cookies são opcionais e restritos ao YouTube. Se o site exigir login, selecione seu próprio arquivo no formato Netscape em **Configurações > Cookies do YouTube**. Não compartilhe esse arquivo. Arquivos locais ausentes ou sem cookies válidos permitem prosseguir sem sessão.
- Use **Configurações > Executar diagnóstico das ferramentas** para verificar os componentes instalados. O GetIt reutiliza verificações bem-sucedidas enquanto os executáveis permanecem inalterados.

# GetIt v0.1.2

### ✨ Novidades e melhorias:
- **Base atualizada:** migração do aplicativo para .NET 10 e Windows App SDK self-contained na publicação x64.
- **Engine de mídia:** configuração automática opcional de FFmpeg/FFprobe após consentimento ou seleção de uma pasta existente; o instalador não inclui os binários e a configuração valida versões, encoders e um teste H.264 sintético.
- **Configuração automática:** após consentimento, o app baixa as versões fixas de FFmpeg/FFprobe BtbN e Deno diretamente dos releases dos fornecedores, valida SHA-256 e funcionalidade e as instala em `%LOCALAPPDATA%\GetIt\Tools`. O instalador não contém esses binários; instalações manuais continuam disponíveis. O download sob demanda não é declarado como isenção jurídica.
- **Runtime JavaScript para YouTube:** Deno pode ser configurado automaticamente para extratores que exigem JavaScript. Os scripts EJS acompanham o executável oficial PyInstaller do yt-dlp; nenhum script separado é obtido.
- **Atualização de engine:** durante a atualização in-place, executáveis FFmpeg/FFprobe/FFplay, Deno e Node.js copiados por versões anteriores são removidos do diretório do aplicativo. Configurações e histórico em `%APPDATA%\GetIt` são preservados; se FFmpeg apontava para a pasta da instalação antiga, configure uma pasta externa após atualizar.
- **Downloads mais confiáveis:** fila sequencial, isolamento dos arquivos de cada operação, preservação contra sobrescrita acidental e retry de análise e download.
- **Presets de download:** perfis MP4, MP3 a 320 kbps e FLAC para novos itens, com personalização individual e opções avançadas MOV e WAV.
- **Links em lote:** pré-visualização de até 50 linhas, com identificação de URLs inválidas e repetidas antes de confirmar a inclusão na fila.
- **Playlists:** prévia de até 50 vídeos com miniaturas e seleção individual; a inclusão não inicia downloads automaticamente.
- **Fila e histórico:** restauração opcional da fila sem iniciar downloads, pesquisa e filtros do histórico, e recuperação local de dados JSON.
- **Interface:** janela redimensionável e maximização nativa, layout adaptável, ajustes de acessibilidade e refinamentos visuais.
- **Reprodução:** o histórico indica quando um item está tocando, com animação horizontal suave para o rótulo.
- **Atualizador:** validação do asset oficial do GitHub e do SHA-256 publicado antes de iniciar o instalador; cancelamento disponível durante o download.
- **Estabilidade:** limites e validação de dados persistidos, recuperação de JSON por cópias locais e tratamento explícito de falhas de engine e atualização.

### Artefato local para validação
- Instalador Inno Setup x64: `bin/Installer/GetIt-Setup-v0.1.2.exe`
- SHA-256: `CE053412189AA05F0EBE4C10890FDD491C46CC610CD4D8BC6EAC55382A624F56`
- O arquivo foi gerado localmente e não foi publicado nem executado. FFmpeg/FFprobe e Deno não são incluídos no instalador; o pacote baixado sob consentimento é uma funcionalidade do aplicativo e não representa, por si só, uma conclusão de conformidade jurídica. A distribuição pública permanece condicionada à revisão das obrigações de terceiros e à validação de instalação/upgrade em ambiente limpo.

# 🚀 GetIt - v0.1.1

### ✨ Novidades e melhorias:
- **Conversão para MOV:** Vídeos baixados agora são convertidos automaticamente para MOV, incluindo a faixa de áudio quando necessário.
- **Aceleração por hardware:** A conversão tenta usar codificadores de GPU compatíveis e recorre à CPU quando eles não estão disponíveis ou falham.
- **Progresso da conversão:** O andamento e o método de conversão são informados durante o download; em caso de falha, o arquivo original é preservado.
- **Links mais confiáveis:** URLs HTTP/HTTPS são normalizadas e links de vídeos do YouTube são identificados para o fluxo de colagem automática.
- **Atualização do yt-dlp:** As versões instalada e estável mais recente podem ser comparadas antes da instalação, e o resultado da atualização é verificado.

# 🚀 GetIt - v0.1.0

### ✨ Melhorias:
- **Atualizações:** Deixe seu app sempre atualizado com as atualizações automáticas!
- **Sobre:** Agora o App mostra a versão do aplicativo

# 🚀 GetIt - v0.0.9

### ✨ Melhorias:
- **Histórico de downloads:** Persistência do histórico em arquivo local, com inclusão de novos itens, limite de 100 registros e opção para limpar.
- **Configurações do aplicativo:** Preferências de pasta de download, tema e colagem automática salvas entre sessões; detecção do tema do Windows.
- **Logs e diagnóstico:** Registro de exceções em arquivo local para facilitar a investigação de problemas.
- **Estrutura e qualidade:** Funcionalidades compartilhadas de metadados e serviços centralizadas no projeto `GetIt.Core`, com testes automatizados e validação de build, testes e formatação no CI.

## GetIt - v0.0.8

### ✨ Melhorias:
- **Fila de downloads:** Links agora são adicionados por uma ação explícita, validados antes da análise e podem ser preparados enquanto os metadados são carregados. O início da fila aguarda a conclusão das análises pendentes.
- **Navegação adaptativa:** Corrigido o layout do painel ao recolher, evitando que o cabeçalho e o rodapé ultrapassem a área compacta.
- **Interface consistente:** Cores e contraste foram unificados entre os temas claro e escuro; foram adicionados estados vazios para a fila, o histórico e o player.
- **Feedback e segurança:** A limpeza do histórico pede confirmação, e a atualização do yt-dlp exibe progresso e resultado.
- **Versão:** Metadados do aplicativo, pacote MSIX e instalador atualizados para 0.0.8.

## GetIt - v0.0.7

### 🐛 Correções:
- **YouTube Bot Block:** Correção crítica de um erro onde o YouTube bloqueava os downloads solicitando "Confirmação de que você não é um robô" (Login Required). O tráfego da engine foi forçado para IPv4, contornando o bloqueio de forma transparente sem exigir login ou cookies do navegador.
- **Melhoria no Tratamento de Erros:** O app agora exibe a mensagem de erro real vinda da engine (yt-dlp) em vez de uma mensagem genérica, facilitando diagnósticos futuros.

*Desenvolvido por Lucas Jordão*
