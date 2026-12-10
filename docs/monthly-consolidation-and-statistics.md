# Consolidados mensais e central de estatísticas

## Escopo e checkout

Implementação em `S:\Projetos Mobile\Frozen Projects\ACS View`. O diretório apresentado em C: não continha o código-fonte do aplicativo. Nenhum commit, push ou release foi executado. As alterações locais de reconciliação/importação de pacientes foram preservadas. O projeto de testes de importação recebeu apenas o link adicional do agregador compartilhado de visitas, além de suas alterações preexistentes.

## Análise anterior à implementação

- `DashboardMetricsService` obtém agregados SQLite; `PatientFilterSqlBuilder` concentra a semântica dos filtros, combinações, condições, CIDs e vacinação. `DashboardFilterKeys` já normaliza a ordem das combinações.
- `OverallViewModel` concentrava construção dos indicadores, preferências de ocultação, ordenação e reconstrução de combinações. Essa resolução foi extraída; a ViewModel continua responsável pelos comandos de edição e apresentação.
- `VisitsService` já usa `VisitDate`, resultados persistidos e evidências em `VisitCareLine`. A limpeza periódica de visitas já era inoperante, preservando o histórico. Os cartões antigos de acompanhamento incluem tentativas; essa semântica foi mantida, enquanto o novo mapa de linhas inclui somente `Completed`.
- `DataChangeTracker` era um contador em memória. Ele agora também notifica o coordenador, mas a recuperação não depende desse evento: revisões SQLite e a impressão digital das preferências persistidas detectam trabalho pendente.
- `SchemaMigrator` estava na versão 9, com migrações transacionais, verificação de integridade e preservação de registros. `RelationalStore` oferece referências e propriedade por perfil. A expansão dos consolidados usa a migração 10. Durante o trabalho surgiu, em paralelo, a migração territorial 11; ela foi preservada e o esquema combinado passou a 11.
- `UserBackupData` já inventaria tabelas, valida propriedade e remapeia identificadores dentro do fluxo criptografado de `EncryptedBackupService`. Foi ampliado esse inventário, sem criar um segundo fluxo de backup.
- Os logins convencional, biométrico e Windows Hello convergem em `App.ResetToAuthenticatedShellAsync`. O processo inicia com login obrigatório; retomada preserva o Shell autenticado. O fechamento foi colocado na convergência da apresentação, antes de criar o Shell autenticado, sem popup dentro do AuthService.
- Perfil, rotas com DI no AppShell, estilos globais, ícones temáticos, CommunityToolkit e seletor de `VisitRecordsPage` foram reaproveitados. Não há nova aba principal nem acesso pelo Overall.
- Os testes existentes são executáveis de console com fontes de produção vinculadas, SQLite real e dados sintéticos. A suíte mensal segue esse padrão; os testes de ViewModel usam somente uma infraestrutura mínima de apresentação, sem simular renderização nativa.

## Arquitetura e persistência

`MonthlySnapshotService` coordena captura e fechamento. `DashboardMetricResolver` resolve os dois grupos sem instanciar a OverallViewModel. Dashboard e snapshots usam a mesma resolução e o mesmo serviço de contagem. `StatisticsService` recebe DTOs históricos e calcula somente resultados derivados. Ele não consulta pacientes, não referencia MAUI e não contém tipos da renderização gráfica.

Não foi criado um repositório vazio ou uma camada de persistência paralela: os serviços existentes já usam `IDatabaseService` e sqlite-net. A implementação segue essa convenção. A dependência SQLite permanece na família sqlite-net já instalada (`sqlite-net-base` no checkout).

### Entidades e relacionamentos

- `MonthlySnapshot`: chave inteira autoincremental, proprietário, ano/mês, captura, fechamento, aviso, primeiro acesso, estado, versão, origem, disponibilidade populacional/de visitas, parcialidade, revisões e impressão digital das preferências.
- `MonthlyMetricSnapshot`: definição semântica determinística, nome, grupo, ordem, resumo dos modificadores, valor anulável e denominador elegível. Sem referências a indivíduos.
- `MonthlyVisitSnapshot`: categoria estável e contagem; catálogo extensível sem novas colunas.
- `MonthlyDemographicSnapshot`: dimensão, categoria e contagem. Sem referências a indivíduos.

Todas as dependentes possuem `UserId`. As FKs compostas `(SnapshotId,UserId)` apontam para `(Id,UserId)` do cabeçalho e usam `ON DELETE CASCADE`. Há índice único por perfil/competência; por snapshot/grupo/identidade; por snapshot/categoria de visita; por snapshot/dimensão/categoria. Triggers validam propriedade, protegem valores encerrados contra inclusão/edição/exclusão direta e permitem a exclusão integral da snapshot pela retenção ou limpeza explícita do perfil. Datas de apresentação e visualização continuam atualizáveis após fechamento.

A migração 10 cria somente estruturas novas; não captura população, não remove tabelas antigas e não altera os registros originais. `IF NOT EXISTS` permite também bancos sintéticos com ledger antigo e objetos posteriores. Inicializações concorrentes continuam serializadas pelo mecanismo existente.

### Indicadores capturados

As métricas visíveis dos grupos Geral e Saúde vêm integralmente do resolvedor, incluindo zeros, combinações, CIDs configurados sem pacientes atuais e modificadores de sexo/idade. O nome, grupo e ordem são congelados na captura. A identidade normaliza combinações, modificadores e caixa; mudanças visuais não criam uma série nova. Filtros efetivamente diferentes criam outra série. Métricas ocultas não são copiadas como indicadores visíveis.

Os filtros agora aceitam uma data explícita, mantendo a data atual como padrão para os consumidores existentes. Gravidez, puerpério, vacinação e cortes etários usam essa referência na captura. Não se chama o calculador atual para reconstruir população de meses antigos.

Os agregados gráficos independentes da configuração incluem população ativa, sexo (`female`, `male`, `indeterminate`, `unknown`), 12 faixas etárias, matriz sexo/idade, ocupação de residências, famílias, residências e pessoas sem residência. Faixas: menores de 1, 1–4, 5–9, 10–19, 20–29, 30–39, 40–49, 50–59, 60–69, 70–79, 80+ e desconhecida. Agregação e agrupamento são SQL; não há carregamento de todos os pacientes na memória. Datas ausentes, futuras e sentinelas vão para desconhecida. Sexo nunca é inferido. Ocupação gráfica considera residentes ativos, inclusive sem família; a métrica legada do dashboard mantém sua definição anterior.

Para saúde, o denominador conserva os componentes populacionais e os modificadores de sexo/idade da definição, retirando condições de saúde do denominador. Vacinação infantil atrasada intersecta o escopo implícito de 0 a 9 anos com os demais modificadores. Ele é persistido junto ao indicador. Percentuais são omitidos quando não há denominador válido ou o valor excede esse denominador. Condições sobrepostas não viram setores de pizza. Não foram gerados cruzamentos combinatórios de saúde por idade/sexo; esses gráficos não são oferecidos sem evidência histórica suficiente.

Visitas preservam total individual, `Completed`, `Absent`, `Refused`, outros resultados, realizadas sem classificação e todas as linhas observadas ou presentes no enum. Contagens por linha usam `COUNT(DISTINCT v.Id)`, somente concluídas e a evidência persistida. Duplicatas de vínculo não multiplicam uma linha; sobreposições entre linhas são permitidas. Intervalos são `[primeiro dia, primeiro dia seguinte)`. Registros legados seguem a normalização de `VisitDate` da migração existente. Não há contagem por paciente distinto, família ou lote no lugar da contagem individual.

## Ciclo de vida, concorrência e recuperação

1. Após autenticação, o checkpoint encerra provisórias anteriores, atualizando apenas as visitas dessas competências a partir dos eventos originais, e conserva a última fotografia populacional.
2. Competências sem fotografia populacional podem receber somente visitas recuperáveis; são identificadas por `Origin=visits-only`, `HasPopulation=false` e `IsPartial=true`. Meses sem evidência continuam ausentes.
3. Retenção transacional por perfil mantém o intervalo de calendário de 12 meses anteriores ao vigente. O histórico de pacientes e visitas nunca é objeto dessa limpeza.
4. Cria-se/atualiza-se a provisória atual. Triggers incrementam `DirtyVersion` após mutações relevantes, incluindo importações SQL. A captura registra `CapturedVersion`. Mudanças nas preferências são detectadas por hash durável; mudança de dia força atualização temporal.
5. Um evento agrupa alterações próximas em 700 ms. Um checkpoint de 30 segundos e a retomada do app cobrem escritores sem eventos, mudanças de data e sessões prolongadas. Cada captura escolhe sua competência atual; nunca regrava a população da provisória anterior durante a virada do mês. O fechamento definitivo dessa pendência espera login.
6. As contagens são obtidas sob controle otimista de revisão: gravação só ocorre se a versão não mudou durante o cálculo. Demografia, visitas e persistência são transacionais. Há até três tentativas; uma falha conserva a fotografia anterior e o marcador pendente.
7. Há um semáforo compartilhado por caminho do banco, validações de proprietário e versão de sessão, CancellationToken e versões de carregamento nas ViewModels. Resultados obsoletos não substituem a competência mais recente.

O fechamento é idempotente. Uma interrupção após fechamento e antes do popup mantém o aviso pendente; `NotificationShownAt` só é gravado no evento `Opened`. Um popup resume múltiplas competências. `ViewedAt` é gravado no primeiro carregamento do consolidado. O botão Visualizar fecha o popup e usa `//profile` seguido da rota existente registrada para a competência. Agora não mantém o acesso permanente pelo Perfil.

**Limites de precisão:** todas as fotografias populacionais encerradas são conservadoramente marcadas como parciais: não se pode provar que a última captura representava o último instante do mês. `CapturedAt`, `ClosedAt`, origem e revisões pendentes são mostrados separadamente. Se o processo morrer antes de uma captura agendada, a revisão durável permite detectar a pendência; não se inventa o estado populacional passado depois da virada.

**Relógio:** um recuo para antes de uma snapshot existente impede nova captura; um salto superior a 45 dias suspende a retenção destrutiva. A suspensão é persistente e conservadora, podendo manter fisicamente dados além da janela. A consulta continua oferecendo apenas as 12 competências anteriores ao mês do dispositivo. Não há ferramenta para liberar manualmente essa suspensão nesta etapa. Falhas de captura não geram aviso de sucesso: a aplicação preserva o último estado e informa a pendência, permitindo uso normal e nova tentativa.

## Backup e limpeza

As quatro tabelas estão em `OwnedTables`, extração, validação, preservação e remapeamento existentes. `SnapshotId` e `UserId` são remapeados; competências, metadados e dependentes são mantidos. O formato criptográfico `.acs` continua na versão 2, com `SchemaVersion` igual ao esquema corrente (11 na rodada final, por causa do trabalho territorial concorrente): a expansão é de inventário/esquema, sem alterar o envelope criptográfico. Backups com esquema anterior a 10 recebem listas vazias das novas tabelas; isso não é corrupção. Competências inválidas/duplicadas e agregados inválidos são rejeitados. Não existe mescla silenciosa nova. As triggers são suspensas somente na transação privada de restauração, conforme o mecanismo preexistente, e recriadas antes da validação.

A limpeza de todos os dados do perfil apaga seus cabeçalhos e dependentes. Limpezas específicas de pacientes/residências não apagam históricos agregados encerrados.

## Interface e gráficos

Todas as páginas, popup, três ContentViews de categoria, seletor mensal e templates são XAML com `x:DataType`. `MonthSelectorView` agora é compartilhado com VisitRecordsPage. A página de consolidados usa linhas compactas, resultados com cores semânticas e VSM para três colunas em janelas largas ou empilhamento vertical. Há uma única rolagem. Perfil e Shell mantêm a hierarquia anterior.

StatisticsPage usa templates XAML para instanciar apenas a categoria visível. A troca desses templates no code-behind é apresentação; não constrói controles/estruturas de página em C#. Filtros e resultados derivados ficam nas ViewModels, com cache por categoria, período, referência e indicadores.

A única exceção de renderização é `HistoricalChartView : GraphicsView, IDrawable`, encapsulado em `Controls/Charts`. Desenho de setores, barras, linhas, pirâmide e matriz exige operações gráficas dinâmicas. Todos os seus hosts continuam XAML. Foi escolhido Microsoft.Maui.Graphics, já incluído no MAUI, sem biblioteca comercial, pacote adicional, armazenamento externo ou custo adicional de distribuição por uma biblioteca de gráficos. Compilações Windows/Android verificam compatibilidade com a versão instalada; não se habilitou AOT/trimming que o Release Android atual mantém desativados.

Gráficos disponíveis: roscas de sexo/ocupação, barras de idade, pirâmide com categorias complementares explicitadas, evolução populacional/territorial e de métricas personalizadas; barras de condições de saúde e evolução de até dois indicadores; resultados de visitas acumulados e mensais empilhados, regularidade com média, evolução de até duas linhas/resultados e mapa de calor mensal. Há alternativas textuais completas para os valores, descrições acessíveis, temas claro/escuro e ausência de animações. A leitura exata ocorre em tooltip desenhado no gráfico, acionado por hover ou toque. A descrição textual completa é preservada apenas para acessibilidade; informações adicionais ficam no botão de informação. Escalas e espaçamento de rótulos se adaptam à largura.

## Definições estatísticas

- Dados inexistentes são `null`/lacunas; zero só aparece quando a competência/categoria foi efetivamente capturada.
- Distribuições usam a competência de referência. Evoluções usam 3, 6 ou 12 competências até a referência selecionada, podendo incluir a competência vigente provisória, identificada explicitamente. Totais de visitas são cumulativos do período; população não é somada entre meses.
- Percentual: `100 * valor / denominador`, somente para denominador positivo e aplicável.
- Média: soma das visitas realizadas em competências encerradas dividida pelo número dessas competências com visitas válidas.
- Desvio padrão populacional: `sqrt(sum((x - média)^2) / n)`, somente com pelo menos duas competências válidas.
- Coeficiente de variação: `100 * desvio / média`, somente com média positiva e desvio definido.
- Variação: `100 * (atual - anterior) / anterior`, somente com duas competências presentes e anterior positivo.
- Máximo e mínimo descritivos consideram somente competências encerradas válidas. Ausência de meses não vira zero; não há interpolação, metas ou avaliação profissional.
- A média na visualização de regularidade é uma referência do período; a série de valores realizados mantém suas lacunas. Férias e outras atribuições são explicitamente mencionadas como fatores contextuais.

## Validação automatizada e limites

A suíte `ACSView.MonthlyTests` cobre atualmente 96 verificações de serviço, SQLite, estatística, backup, ViewModel e contratos XAML. Inclui primeira captura, viradas de mês/ano, fevereiro bissexto, sessão ativa, lacunas de uso, retenção real de 12 competências, relógio anormal, concorrência, falha injetada na transação, recuperação, troca de perfil durante cálculo, identidade, modificadores, zero, ocultação, equivalência com resolvedor, sobreposição/duplicação de linhas, limites de visitas, nulidade estatística, demografia, criptografia/remapeamento, legado, popup/rota e descarte de carregamento obsoleto. Contratos XAML não são execução visual do Shell.

Resultados finais de builds e suítes estão no bloco de evidências ao final deste documento. Logs locais ficam em `tmp/monthly-*.log`, sem dados pessoais. Medição local sintética com 1.000 inclusões: aproximadamente 51 ms para captura (varia entre execuções); não é benchmark de Android nem garantia para bases grandes. A renderização em hardware real, toque, leitores de tela, Hello/biometria reais e navegação nativa não foram verificados nesta execução.

## Roteiro manual

1. Usar um perfil de teste isolado; conferir dashboard, ocultações e combinações, depois acessar Perfil → Consolidados mensais. Na primeira utilização sem visitas antigas, as competências encerradas devem aparecer sem dados.
2. Com banco sintético de competência anterior, autenticar por senha e pelos meios locais disponíveis; conferir um único popup, texto parcial, Agora não e ausência de reapresentação. Repetir interrompendo o processo antes da abertura do popup para verificar retomada.
3. Visualizar pelo popup: conferir aba Perfil, competência solicitada, rota de retorno e resseleção da aba. Alternar abas sem perder os estados previstos pelo Shell.
4. Navegar pelos 12 meses, conferir limites e meses ausentes. Comparar valores com a última captura e visitar registros individuais, inclusive retroativos, sem alterar encerrados.
5. Abrir Estatísticas pela toolbar; alternar categorias, períodos, referência e dois indicadores; conferir histórico de métricas removidas, lacunas, zeros, percentuais, média e demais medidas.
6. Testar Windows em larguras abaixo/acima de 1100 e Android em orientação/tamanho disponíveis, nos dois temas. Conferir rolagem única, textos longos, legendas e alternativas acessíveis.
7. Exportar `.acs` com perfil sintético e restaurar em instalação/perfil de teste; conferir competências, estados de aviso, relações e preservação dos demais perfis. Testar também um `.acs` antigo.
8. Em ambiente descartável, simular virada com sessão ativa, reabrir/login e relógio anormal. Nunca ajustar o relógio ou restaurar fixtures sobre dados reais para esse teste.

## Inventário de arquivos

### Criados

- `Application/DTOs/MonthlySnapshotDto.cs`
- `Application/DTOs/StatisticsDtos.cs`
- `Application/Interfaces/IDashboardMetricResolver.cs`
- `Application/Interfaces/IMonthlySnapshotService.cs`
- `Application/Interfaces/IStatisticsService.cs`
- `Controls/Charts/HistoricalChartView.cs`
- `Controls/MonthSelectorView.xaml`
- `Controls/MonthSelectorView.xaml.cs`
- `Domain/Entities/MonthlyDemographicSnapshot.cs`
- `Domain/Entities/MonthlyMetricSnapshot.cs`
- `Domain/Entities/MonthlySnapshot.cs`
- `Domain/Entities/MonthlyVisitSnapshot.cs`
- `Domain/Enums/SnapshotStatus.cs`
- `Infrastructure/Data/Migrations/MonthlySnapshotSchema.cs`
- `Resources/Styles/MonthlyStatistics.xaml`
- `Tests/ACSView.MonthlyTests/ACSView.MonthlyTests.csproj`
- `Tests/ACSView.MonthlyTests/PresentationSupport.cs`
- `Tests/ACSView.MonthlyTests/Program.cs`
- `UseCases/Services/DashboardMetricResolver.cs`
- `UseCases/Services/MonthlyDemographicAggregation.cs`
- `UseCases/Services/MonthlySnapshotCoordinator.cs`
- `UseCases/Services/MonthlySnapshotService.cs`
- `UseCases/Services/StatisticsService.cs`
- `UseCases/Services/VisitMonthlyAggregation.cs`
- `ViewModels/MonthlyClosingPopupViewModel.cs`
- `ViewModels/MonthlyConsolidationViewModel.cs`
- `ViewModels/StatisticsViewModel.cs`
- `Views/MonthlyConsolidationPage.xaml`
- `Views/MonthlyConsolidationPage.xaml.cs`
- `Views/MonthlyConsolidationPopup.xaml`
- `Views/MonthlyConsolidationPopup.xaml.cs`
- `Views/StatisticsPage.xaml`
- `Views/StatisticsPage.xaml.cs`
- `Views/StatisticsViews/HealthStatisticsView.xaml`
- `Views/StatisticsViews/HealthStatisticsView.xaml.cs`
- `Views/StatisticsViews/PopulationStatisticsView.xaml`
- `Views/StatisticsViews/PopulationStatisticsView.xaml.cs`
- `Views/StatisticsViews/VisitStatisticsView.xaml`
- `Views/StatisticsViews/VisitStatisticsView.xaml.cs`

### Modificados para esta funcionalidade


- `Application/DTOs/VisitMonthlyOverviewDto.cs`
- `Application/Interfaces/IDashboardMetricsService.cs`
- `Application/Querying/PatientFilterSqlBuilder.cs`
- `Domain/ValueObjects/DataChangeTracker.cs`
- `Infrastructure/Data/Backups/UserBackupData.cs`
- `Infrastructure/Data/Migrations/SchemaMigrator.cs`
- `Infrastructure/DependencyInjection/ServiceCollectionExtensions.cs`
- `Tests/ACSView.BugRegressionTests/ACSView.BugRegressionTests.csproj`
- `Tests/ACSView.ImportTests/ACSView.ImportTests.csproj`
- `Tests/ACSView.MigrationTests/ACSView.MigrationTests.csproj`
- `UseCases/Services/DashboardMetricPreferencesService.cs`
- `UseCases/Services/DashboardMetricsService.cs`
- `UseCases/Services/UserDataCleanupService.cs`
- `UseCases/Services/VisitsService.cs`
- `ViewModels/OverallViewModel.cs`
- `ViewModels/ProfileViewModel.cs`
- `Views/App.xaml`
- `Views/App.xaml.cs`
- `Views/AppShell.xaml.cs`
- `Views/Profile.xaml`
- `Views/VisitRecordsPage.xaml`

### Compatibilidade com alterações concorrentes

O módulo de mapas foi removido. Os ajustes específicos de associação automática e das páginas territoriais não fazem mais parte do aplicativo; o consolidado mensal e as estatísticas permanecem independentes dele.

As seguintes fixtures usam perfis sintéticos explícitos para identificar a propriedade dos cadastros testados:

- `Tests/ACSView.BugRegressionTests/DashboardPregnancyRegressionTests.cs`
- `Tests/ACSView.BugRegressionTests/HouseNumberFilterTests.cs`
- `Tests/ACSView.MigrationTests/AdvancedFilterTests.cs`
- `Tests/ACSView.MigrationTests/Program.cs`
- `Tests/ACSView.MigrationTests/QuickVisitTests.cs`
- `Tests/ACSView.MigrationTests/VectorControlTests.cs`

O inventário não atribui à funcionalidade as alterações preexistentes de reconciliação/importação. `docs/monthly-consolidation-and-statistics.md` é o relatório técnico desta implementação.

## Evidências finais

- 15 projetos de testes executados. A suíte mensal tem **96 verificações aprovadas** no checkout atual, com as migrações 10 e 11 coexistindo; também houve execução isolada da funcionalidade com o esquema 10.
- Migração e integração relacional: **486** verificações; regressões: **104**; backup: **120** (inclui ampliações do trabalho concorrente); autenticação: **166**; métricas: **32**; sessões: **6**; carregamento de pacientes: **34**; Bolsa Família: **22**; parentesco: **85**; lembretes: **32**; atualizador: **31**; snackbar: **14**. Importação e testes gerais também aprovados.
- As falhas intermediárias de idempotência, de fixtures sem perfil e de fila territorial para dados órfãos foram corrigidas; os checks afetados foram executados novamente. Não se desabilitaram restrições de segurança para fazer os testes passarem.
- O teste mensal mede agregação com 1.000 inclusões sintéticas; consultar `tmp/monthly-ACSView.MonthlyTests.log` para o tempo da última execução. O valor de aproximadamente 51 ms citado acima corresponde a uma rodada anterior desta mesma sessão.
- `git diff --check` sem erros. Os arquivos desta funcionalidade foram revisados quanto a UTF-8 e às alterações preexistentes.

| Plataforma | Configuração | Resultado | Avisos |
| --- | --- | --- | ---: |
| Windows | Debug | Aprovado, 0 erros | 311 |
| Windows | Release, WindowsPackageType=None | Aprovado, 0 erros | 558 |
| Android | Debug | Aprovado, 0 erros | 50 |
| Android | Release | Aprovado, 0 erros | 297 |

A última rodada Release encerrou em 08/12/2026 às 20:13, horário local. Os avisos incluem nulabilidade, MVVMTK0045 e bindings Source de páginas existentes. Não foram encontrados avisos apontando para os arquivos novos de consolidação/estatística, nem erros de bindings XAML nesses arquivos. Os builds não comprovam renderização, assinatura de distribuição, instalação ou funcionamento em dispositivo. O checkout recebeu alterações territoriais em paralelo; os resultados são os observados na rodada indicada.

Comandos de reprodução (usar `-c Debug` ou `-c Release` conforme necessário):

```powershell
dotnet run --project Tests/ACSView.MonthlyTests
dotnet build "ACS View.csproj" -c Release -f net10.0-windows10.0.19041.0 -p:TargetFrameworks=net10.0-windows10.0.19041.0 -p:WindowsPackageType=None
dotnet build "ACS View.csproj" -c Release -f net10.0-android -p:TargetFrameworks=net10.0-android
```

- **Não validado:** uso visual/nativo em Windows ou Android, leitores de tela, biometria/Hello físicos, instalação e restauração por picker em dispositivo, desempenho gráfico real. O roteiro manual acima continua necessário.
- Não houve commit, push, instalação em dispositivo ou publicação.


## Correção de 09/12/2026 — importações e mês vigente

A consulta agora inicia no mês vigente, identificado como parcial/provisório, mantendo acesso às 12 competências anteriores. `ReadAvailableAsync` atualiza a provisória e reúne população histórica arquivada com visitas atuais. Para fechamentos válidos, preserva a base arquivada e soma somente importações criadas depois do fechamento; para o mês em aberto ou competências sem arquivo, consulta os registros individuais. Exclusões posteriores de pacientes/visitas não subtraem os valores já arquivados. Inclui importações posteriores ao fechamento e competências com visitas mas sem snapshot populacional; nestas, não inventa população nem persiste um novo fechamento.

`ReadClosedAsync` continua retornando os valores arquivados imutáveis. A consulta identifica explicitamente quando as visitas diferem do fechamento. População, métricas de saúde e valores territoriais encerrados não são reconstruídos com cadastros atuais. Não houve alteração das regras de classificação do importador.

As páginas recarregam ao retornar da navegação, conservando competência, categoria e seleção de indicadores. Estatísticas permitem selecionar o mês atual e mostram aviso de parcialidade; totais e taxas incluem os eventos disponíveis no período, mas média mensal, desvio padrão, coeficiente de variação, máximo e mínimo descritivos consideram apenas competências encerradas. A distribuição de visitas por sexo identifica sua referência como sexo cadastral na consulta, sem alegar evidência histórica do evento.

Os testes de regressão usam o importador real com dados sintéticos, incluindo importações retroativas após fechamento, atualização do mês vigente, descarte de cache obsoleto, preservação do arquivo fechado e isolamento por perfil. Nesta correção, passaram **117 verificações mensais**, **516 verificações de migração/importação** e **124 de backup**, com dados sintéticos. Os builds Windows e Android passaram em Debug durante a implementação e em Release com o código final, sem erros. No Release final foram registrados 577 avisos no Windows e 297 no Android, nas áreas já existentes; não foram encontrados avisos nos arquivos de consolidação/estatísticas alterados. `git diff --check` passou. A validação visual em dispositivo permanece pendente.

Para conferir manualmente: importe visitas de uma competência encerrada e do mês atual; abra Perfil → Consolidados mensais e confira o mês vigente parcial. Volte ao mês importado e observe a indicação de complemento por importações. Acesse Estatísticas e recarregue/retorne após nova importação; a competência e os filtros devem permanecer selecionados, com os totais atualizados. A média/regularidade não deve contar o mês em aberto. O aviso de conclusão continua reservado ao fechamento no login; a consulta não reabre o arquivo mensal.

## Gráficos interativos — legenda compacta

Os cartões usam `HistoricalChartPanel.xaml`: título, competência/período curto, gráfico e legenda de cores, sem a lista textual de todos os valores. Os detalhes de contexto ficam no botão de informação (hover ou clique/toque). Quantidades e percentuais são mostrados sobre o gráfico ao apontar ou tocar no elemento. Em séries temporais, o tooltip reúne os valores da competência, inclusive zeros e valores indisponíveis. Na pirâmide, a legenda identifica Feminino e Masculino pelas mesmas cores dos respectivos lados; roscas usam legendas por categoria, sem números permanentes. A lista textual completa permanece apenas como descrição semântica para acessibilidade.

`HistoricalChartLayout` centraliza geometria e hit testing para evitar divergência entre desenho e área interativa. A geometria é reutilizada durante o movimento do ponteiro e recalculada ao mudar os dados ou tamanho. Arrastar para rolar não seleciona pontos; sair com o mouse ou tocar novamente fecha a informação. Os testes sintéticos de interação cobrem pirâmide em três larguras, setores/centro da rosca, barras, linhas, barras empilhadas, matriz de calor, lacunas e zeros. A validação de eventos em dispositivo físico permanece separada da compilação e dos testes de geometria.

Validação da legenda compacta: 161 verificações mensais aprovadas, incluindo geometria e seleção dos elementos. Windows Debug e Release e Android Release compilaram sem erros. Nenhum aviso foi apontado para os novos componentes de gráficos; persistem os avisos anteriores do projeto. Não foi realizada interação visual em dispositivo físico nesta rodada. Não houve commit, push ou publicação.



## Correção da seleção e comparação de saúde — 09/12/2026

A seleção é resolvida pela chave semântica da métrica, respeitando o grupo original. O serviço e os seletores compartilham um catálogo de nomes obtido da competência mais recente, independentemente da ordem de leitura. Renomeações não trocam a identidade nem os valores; o nome arquivado no consolidado permanece intacto.

Quando dois indicadores são selecionados, a distribuição utiliza barras agrupadas na ordem indicador/comparação. A legenda associa cada nome à mesma cor usada na evolução. Os números e percentuais continuam no hover/toque, com denominador individual. Selecionar somente a comparação também filtra corretamente; limpar ambos restaura todas as condições. Ausência de uma métrica produz dado indisponível, sem substituição por outro indicador ou zero.

Os Pickers têm bindings compilados para Name e opções distintas de limpeza. A ViewModel guarda chaves por categoria, restaura as seleções após substituir ItemsSource e suspende cálculos durante essa substituição, inclusive diante de resets síncronos do Picker nativo. O cache usa tupla de filtros, evitando colisões entre chaves que contêm delimitadores.

Não há migração, alteração de snapshots, backup ou dependência nova nesta correção. O desenho das barras agrupadas reutiliza o renderizador GraphicsView existente; a página, os seletores e a legenda continuam em XAML.

Validação automatizada: 187 verificações mensais aprovadas, incluindo 26 novas em HealthStatisticsSelectionTests.cs. Cobrem nomes renomeados, ordenação, seleção isolada, troca dos indicadores, chaves com modificadores, zero, lacunas, denominadores, categorias, refresh com reset do Picker e hit testing em larguras de 320 e 900. Logs: tmp/health-selection-tests.log.

Roteiro manual: abrir Estatísticas → Saúde, selecionar dois indicadores com valores diferentes e conferir nomes, cores e valores nas barras e na evolução; inverter os indicadores; mudar a competência; limpar cada seletor; alternar categorias e recarregar. Repetir em Windows e Android, nos dois temas. A interação nativa real permanece pendente nesta rodada.

Builds desta correção: Windows Release (WindowsPackageType=None), 0 erros/578 avisos; Android Release, 0 erros/298 avisos. Nenhum aviso aponta para os arquivos alterados nesta correção. Logs: tmp/health-selection-windows-release.log e tmp/health-selection-android-release.log. git diff --check e verificação de whitespace dos arquivos novos passaram. Sem commit, push ou publicação.
