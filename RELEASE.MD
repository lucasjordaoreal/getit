# GetIt v0.1.2

### ✨ Novidades e melhorias:
- **Base atualizada:** migração do aplicativo para .NET 10 e Windows App SDK self-contained na publicação x64.
- **Engine de mídia:** configuração automática opcional de FFmpeg/FFprobe após consentimento ou seleção de uma pasta existente; o instalador não inclui os binários e a configuração valida versões, encoders e um teste H.264 sintético.
- **Configuração automática:** após consentimento, o app baixa as versões fixas de FFmpeg/FFprobe BtbN e Deno diretamente dos releases dos fornecedores, valida SHA-256 e funcionalidade e as instala em `%LOCALAPPDATA%\GetIt\Tools`. O instalador não contém esses binários; instalações manuais continuam disponíveis. O download sob demanda não é declarado como isenção jurídica.
- **Runtime JavaScript para YouTube:** Deno pode ser configurado automaticamente para extratores que exigem JavaScript. Os scripts EJS acompanham o executável oficial PyInstaller do yt-dlp; nenhum script separado é obtido.
- **Atualização de engine:** durante a atualização in-place, executáveis FFmpeg/FFprobe/FFplay, Deno e Node.js copiados por versões anteriores são removidos do diretório do aplicativo. Configurações e histórico em `%APPDATA%\GetIt` são preservados; se FFmpeg apontava para a pasta da instalação antiga, configure uma pasta externa após atualizar.
- **Downloads mais confiáveis:** fila sequencial, isolamento dos arquivos de cada operação, preservação contra sobrescrita acidental e retry de análise e download.
- **Presets de download:** MP3 a 320 kbps é o preset inicial para novos links; MP4 e FLAC também estão disponíveis, com personalização individual e opções avançadas MOV e WAV.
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
