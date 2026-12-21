# Auditoria de memória do ACS View

## Baseline e evidências

O checkout de referência é o commit 0e13af2. A observação de mais de 260 MB veio do relato inicial, sem identificação da plataforma, da métrica ou do cenário estabilizado. O ADB respondeu com a lista de dispositivos vazia. O aplicativo Windows não foi executado sobre o perfil de uso diário. A comparação requer uma sessão isolada com uma base exclusivamente fictícia. A retenção pelo DI foi identificada por inspeção do código. A magnitude do impacto, as raízes sobreviventes, o heap nativo, os bitmaps e a fluidez ainda precisam de profiling.

| Cenário | Antes | Depois | Redução | Status |
|---|---:|---:|---:|---|
| Inicialização e login | N/D | N/D | N/D | Profiling pendente |
| Cinco abas e rolagem de pacientes e residências | N/D | N/D | N/D | Profiling pendente |
| 50 popups e alternância de módulos | N/D | N/D | N/D | Profiling e rastreamento de raízes pendentes |
| Sugestões e histórico de visitas | N/D | N/D | N/D | Profiling pendente |
| Importações de pacientes e visitas | N/D | N/D | N/D | Profiling pendente |
| Exportação e restauração | N/D | N/D | N/D | Profiling pendente |
| Estatísticas e consolidados | N/D | N/D | N/D | Profiling pendente |
| Logout, segundo plano e uso prolongado | N/D | N/D | N/D | Profiling pendente |

## Ciclo de vida e interface

- ServiceCollectionExtensions, PersonsInfoPopupService e PersonsInfo. A factory anterior resolvia um transient descartável pelo contêiner raiz. O descarte manual executava a limpeza da ViewModel, mas o DI a mantinha referenciada. Cada chamada possui agora um escopo assíncrono que termina após o resultado do popup ou uma falha. O serviço desassocia os eventos e a ligação com a ViewModel antes de o escopo descartá-la. Popups encadeados possuem escopos independentes.
- PatientHealthSession e PersonsInfoHealthViewModel. Resultados e views de saúde pertencem ao popup e ao paciente. O catálogo limita as chaves. A invalidação cancela a consulta e rejeita o resultado antigo por geração. No encerramento, a sessão cancela leituras, aguarda as operações antes de liberar as fontes de cancelamento e o semáforo, e remove os resultados armazenados. O messenger usa referências fracas e a ViewModel remove sua inscrição.
- MainApplication. Android consulta a classificação de pouca RAM do sistema. Em dispositivos dessa classe, os módulos secundários carregam sob demanda. Nos demais, o pré-carregamento é sequencial e deixa de iniciar novos módulos durante um minuto após o sinal de trim. Leituras já iniciadas e operações clínicas seguem o ciclo de vida de seus proprietários. Windows mantém pré-carregamento sequencial.
- App, AppShell e ServiceProviderRouteFactory. O Shell continua por sessão, com cinco páginas sob demanda. O logout substitui o Shell. As rotas secundárias auditadas resolvem páginas e ViewModels não descartáveis. O Shell remove inscrições de tema e navegação e descarta a integração desktop na desmontagem. A pilha, formulários, filtros, rolagem e resseleção continuam sob o gerenciamento existente.
- AllVisitsViewModel, VisitSuggestionsViewModel e VisitSuggestionsPage. Os Commands dessas telas são reutilizados. A tela de sugestões entrega 40 cartões ao controle por vez, na ordem global. A página é proprietária da lista e cancela a leitura ao sair. Reaparecer reaproveita o resultado se dia, versão e sessão coincidirem. A aba principal retém cinco cartões e admite atualização explícita. Pacientes e residências já têm paginação SQLite de 30 itens, DTOs e preservação de offset. A virtualização dos controles nativos e o custo de percorrer a lista inteira aguardam medição.

## Consultas, operações pesadas e caches

- SQLitePatientRepository. CNS é buscado pelo proprietário e os IDs solicitados, em lotes parametrizados de 400 pacientes. Coleções vazias dispensam a consulta. SchemaMigrator adiciona um índice por usuário e paciente. Os índices de leitura são aditivos e instalados na inicialização, sem mudança da versão lógica do esquema. A conexão SQLite compartilhada segue em uso.
- VisitsService e IVisitsService. A seleção percorre até 128 pacientes ativos do território por lote. Cinco consultas de relacionamentos por lote substituem a materialização do perfil inteiro. Condições, benefícios, datas de visitas e linhas de cuidado usam projeções. O resumo individual reutiliza o mesmo cálculo. Existe índice de visitas por usuário, paciente e data. A prévia mantém cinco candidatos entre lotes. A página completa mantém cartões reduzidos em quantidade proporcional às sugestões. O histórico de cada lote permanece completo. Um paciente com histórico excepcionalmente longo ainda pode gerar um pico. A ordem usa os mesmos critérios e preserva empates entre lotes com uma lista compacta de IDs na ordem do índice anterior, por residência, família e ID. O EXPLAIN QUERY PLAN em esquema sintético equivalente reproduziu a ordem no índice e identificou que o índice alternativo de visitas podia ler por perfil inteiro. A seleção de histórico direciona a consulta para o índice por perfil e paciente. Condições, gestações e linhas de cuidado também recebem índices aditivos para os predicados dos lotes.
- SpreadsheetReader. O leitor de XLSX processa uma linha XML ou entrada de texto compartilhado por vez. As linhas normalizadas permanecem disponíveis para a reconciliação. O leitor XLSX limitado usa o stream de origem quando posicionável e no início, evitando copiá-lo integralmente. O fallback conserva o limite existente de 16 MiB. As validações do arquivo, datas, duplicidades e a atomicidade continuam no fluxo existente. XLS binário já usa leitura sequencial e HTML/MHTML seguem com seus leitores atuais.
- BackupEncryptionService. O exportador reserva o digest antes de serializar, evitando deslocar o JSON inteiro e um possível crescimento de capacidade no fim. O formato v1, o limite de 64 MiB e a autenticação antes de desserializar continuam os mesmos. O documento por perfil e o payload ainda coexistem em memória.
- StatisticsViewModel. A página limita o cache de gráficos a oito combinações. Invalidação ao recarregar a série ou atingir o limite. A ViewModel é proprietária dos resultados e filtros. Os snapshots encerrados seguem a lógica existente. O cache CEP é persistente e guarda endereços consultados, sem objetos de pacientes.
- Telefone e CNS individual já usam paciente e perfil. Histórico de visitas agrupado, CID, vacinação, relações familiares, notificações, controle vetorial, árvore e recursos gráficos ainda precisam de medição para justificar mudanças adicionais. A política Android limita pré-carregamento especulativo. Descarregar listas preservando posição e descartar views de sessões ainda ativas exigem validação do fluxo nativo.

## Diagnóstico e reprodução

MemoryDiagnostics amostra em builds Debug, sem histórico interno e sem dados pessoais. Registra estimativa gerenciada, heap e fragmentação na última coleta, bytes alocados desde o início e coletas por geração. No Windows registra também Working Set e memória privada. Os pontos atuais são inicialização, troca de Shell, popup individual e sinal de trim Android.

1. Use uma base exclusivamente fictícia, com múltiplos perfis e histórico representativo, em ambiente dedicado. Compare builds equivalentes da revisão de referência e da versão modificada. Faça três repetições com processo novo, mesma sequência e tempo de estabilização.
2. No Windows, colete Working Set e Private Bytes via Monitor de Desempenho ou Get-Process -Id <PID>. No Visual Studio Memory Usage compare snapshots após login, as cinco abas, 50 popups fechados e logout. Inspecione as raízes de PersonsInfoViewModel, PersonsInfo, PatientHealthSession e do Shell anterior.
3. Confirme a conexão Android com adb devices -l. Colete adb shell dumpsys meminfo com.texdiego.acsview em cada marco e adb shell dumpsys procstats --hours 3 após uso prolongado. Registre PSS, RSS e componentes nativos em colunas independentes. Use o profiler do dispositivo para comparar sobreviventes e bitmaps.
4. Abra e feche popups por formas diferentes, alterne módulos, percorra as listas, abra histórico e sugestões, importe arquivos grandes, exporte e restaure a base, navegue nos gráficos, alterne perfis, coloque o app em segundo plano e retome. Registre pico, valor estabilizado e duração de cada operação. Durante trim, confira módulo sob demanda e edição ativa.
5. Repita com Release equivalente. Android Release mantém PublishTrimmed=false e RunAOTCompilation=false. A avaliação de AOT, trimming e geração de XAML precisa medir APK, inicialização e memória e validar SQLite, serialização e importadores em dispositivos representativos antes de mudar a publicação.

Os testes de integração usam dados fictícios. Cobrem o cálculo antes e depois de carregar mais de um lote, cancelamento, regras de visitas, invalidação de saúde, importações, consolidados e compatibilidade do backup. O harness .NET não reproduz descarte de handlers, eventos físicos de popup ou fluidez.

## Validação local

- As 15 suítes executáveis em Tests passaram. A repetição final da suíte relacional passou em 564 verificações, incluindo o desempate por residência, família e ID, a equivalência da prévia, os cartões compactos, o cancelamento e o isolamento do CNS.
- O teste do serviço de popup usa o contêiner de DI real e substitutos para MAUI. Verifica que 50 ViewModels ficam coletáveis antes de descartar a raiz, e que o cancelamento encadeado e a falha de apresentação encerram os escopos uma única vez.
- A suíte de backup passou em 115 verificações, incluindo leitura v1, detecção de adulteração, isolamento e restauração. Os testes de importação, atualização, saúde e consolidação também passaram. Execute cada suíte com dotnet run --project Tests/<projeto>.
- Os builds de desenvolvimento Android e Windows concluíram com avisos e zero erros. A execução dos cenários da tabela e a medição de memória continuam pendentes.
