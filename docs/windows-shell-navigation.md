# Navegação do Shell no Windows

Implementação local de 02/12/2026. Sem commit, publicação ou alteração de versão.

## Checkout e versões

- Código efetivo: `S:\Projetos Mobile\Frozen Projects\ACS View`, branch `master`.
- SDK .NET: `10.0.402`; pacote resolvido `Microsoft.Maui.Controls/10.0.110`; Windows App SDK `2.4.0`.
- As alterações que já existiam em AddRegister, DesktopAddRegister, VetorialControl e VisitRecords foram preservadas.
- Entidades, banco, migrações, regras clínicas, autenticação e renderer Android não foram alterados por esta implementação. A página de segurança apenas expõe seu estado de operação para impedir o retorno durante uma operação.

## Decisão sobre Perfil

O código da tag exata do MAUI foi inspecionado:

- [ShellItemHandler.Windows.cs](https://github.com/dotnet/maui/blob/10.0.110/src/Controls/src/Core/Handlers/Shell/ShellItemHandler.Windows.cs): `MapMenuItems`, `UpdateCurrentItem`, `OnNavigationTabChanged`.
- [NavigationViewItemViewModel.cs](https://github.com/dotnet/maui/blob/10.0.110/src/Core/src/Platform/Windows/NavigationViewItemViewModel.cs): `SyncItems` associa os modelos às seções na ordem de `IShellItemController.GetItems()`.
- [NavigationViewExtensions.cs](https://github.com/dotnet/maui/blob/10.0.110/src/Core/src/Platform/Windows/NavigationViewExtensions.cs): as atualizações de aparência percorrem `MenuItemsSource` como `IList<NavigationViewItemViewModel>`.
- [ShellSectionHandler.Windows.cs](https://github.com/dotnet/maui/blob/10.0.110/src/Controls/src/Core/Handlers/Shell/ShellSectionHandler.Windows.cs): reconstrói a apresentação nativa a partir da pilha da seção, sem apagar essa pilha ao alternar abas.

Uma primeira experiência com `FooterMenuItemsSource` exibiu Perfil à direita na janela real, mas foi descartada: embora a associação de seleção permaneça possível com os mesmos modelos, retirar Perfil da fonte principal deixa suas propriedades de aparência fora das atualizações do MAUI. Uma projeção `object[]` também perde o tipo genérico esperado pelas extensões de aparência. Não há projeção de fontes na implementação final.

`DesktopShellNavigation` mantém a fonte original e os controles originais. No template do NavigationView, a coluna dos itens passa a ocupar o espaço flexível antes reservado à coluna vazia. Um `NonVirtualizingLayout` no `TopNavMenuItemsHost` mede a soma das larguras naturais e posiciona o item associado a `ShellContent.Route == "profile"` no fim da largura disponível. Os demais permanecem agrupados no começo. Não há aba vazia, largura fixa para preencher o espaço, nova barra, botão simulado ou acesso por reflection a membros do MAUI.

A associação modelo/seção usa a correspondência comprovada em `MapMenuItems/SyncItems`, não texto nem índice fixo de Perfil. A medição informa a soma natural dos itens para manter o mecanismo de overflow do NavigationView. O repeater de overflow conserva seu layout original. Seleção, ícones, template, cores, hover, pressed, teclado e automação permanecem sob responsabilidade dos controles e modelos originais.

A personalização depende dos nomes `TopNavMenuItemsHost` e `TopNavGrid` do template WinUI instalado. Se não forem encontrados, mantém-se o layout original. Uma atualização de MAUI/WinUI exige revalidar esses pontos de integração e o overflow.

## Resseleção e pilhas

O único gatilho é `NavigationView.ItemInvoked`. A seção invocada é comparada por referência com `CurrentItem.CurrentItem` imediatamente nesse evento. A implementação WinUI consultada em [NavigationView.cpp](https://github.com/microsoft/microsoft-ui-xaml/blob/main/controls/dev/NavigationView/NavigationView.cpp), em `ChangeSelection`, emite `ItemInvoked` antes de `SelectionChanged`; o handler MAUI muda a seção no segundo evento. A sequência ainda precisa ser exercitada integralmente na interface final instalada.

Trocas de aba, rotas programáticas, Loaded, tema, tamanho e OnAppearing não chamam a restauração. `AppShell` usa `section.Navigation.PopToRootAsync(false)` somente quando há páginas secundárias. Depois verifica novamente seção, sessão, pilha e página raiz antes de invocar `ITabReselectionAware`. Cancelamento de navegação deixa a pilha com páginas secundárias e impede a limpeza da raiz. As demais pilhas não são alteradas.

Isso também abrange páginas abertas com `PushAsync`, como o histórico de importação, sem enumerar rotas. A arquitetura de DataTemplates/DI, os tempos de vida e as instâncias das páginas são mantidos.

## Estado de cada aba

- **Pessoas:** reutiliza `ClearFiltersAsync`, restaura pesquisa vazia, ALL, DTO padrão e ordenação por nome crescente; atualiza título, resumo e indicadores de filtro. Limpa ScrollToId, invalida posicionamentos pendentes e volta à primeira página de 30 itens. Mantém o significado de ALL e o isolamento já existentes.
- **Casas:** `ResetTabAsync` limpa a pesquisa e então reutiliza `ClearFiltersAsync`, restaurando All/HouseNumberFilterDto/paginação. O botão convencional de limpar filtros continua preservando SearchText.
- **Início:** executa a alternância existente `SwitchView("0")` quando necessário e retorna as listas/rolagens ao início. Não restaura preferências, não reordena métricas e não força recálculo.
- **Visitas:** retorna à raiz pela pilha e restaura a rolagem. No Windows, OnAppearing reaproveita o resumo quando dia, sessão e DataChangeTracker continuam iguais. Atualização explícita continua forçando a consulta; alteração de dados invalida o cache. O Android mantém o carregamento no OnAppearing anterior.
- **Perfil:** somente retorna à raiz; na própria raiz, não executa navegação nem restauração adicional.

As Views controlam rolagem e encaminham a restauração de dados às ViewModels. OnAppearing das raízes não inicia uma consulta intermediária durante o retorno coordenado à raiz.

## Consultas e indicadores

A restauração cancela debounce pendente e invalida versões de carregamento. Pessoas passa um clone do filtro para cada consulta e verifica a versão novamente dentro do callback de atualização na thread principal. Assim, uma consulta antiga ou um callback já enfileirado não substitui os resultados restaurados. A paginação continua incremental, sem materializar todos os registros.

`IsResettingTab` suprime TextChanged apenas durante a atribuição síncrona de SearchText vazio. Não permanece ativo enquanto o SQLite responde, permitindo uma nova pesquisa legítima durante o carregamento. Casas usa o mesmo princípio. Uma lista padrão já atualizada na primeira página evita uma nova consulta.

A resseleção não apaga `_lastMetricNavigationId`, `_condition` nem o marcador de filtro legado em Registers. Assim, os parâmetros consumidos continuam reconhecidos. Casas também preserva o ID consumido e, exclusivamente no Windows, ignora repetição do último filtro legado sem ID. Uma navegação com um novo metricNavigationId continua sendo aceita. A supressão transitória já existente de Registers não foi removida.

## Concorrência, confirmações e operações críticas

`TabReselectionCoordinator` serializa as restaurações e libera a trava inclusive em falhas. Sua revisão invalida trabalho após navegação externa ou descarte do Shell, inclusive quando o usuário sai e retorna à mesma seção antes de uma operação terminar. As Views recebem uma função de validade para não reposicionar uma página que deixou de ser ativa.

O AppShell verifica todas as páginas da pilha, não apenas a visível:

- Backup bloqueia operações ocupadas e reinício obrigatório; valores de senha/resumo pendentes exigem confirmação.
- Importação bloqueia enquanto `IsImporting`, inclusive etapas canceláveis: a resseleção não cancela automaticamente a operação.
- Limpeza bloqueia operações em andamento.
- Segurança bloqueia processamento e exibição do código de recuperação.
- Outras páginas secundárias com IsBusy/IsRunning/IsLoading ficam bloqueadas enquanto a operação termina.
- Páginas secundárias sem um contrato que declare ausência de estado descartável exigem confirmação via IDialogService. Isso protege formulários existentes e futuros.
- Importação ociosa, limpeza ociosa e histórico de importação declaram não precisar de confirmação de descarte. Guardas de páginas intermediárias continuam sendo avaliados.
- Modais e popups abertos impedem a ação; o overflow da própria barra é distinguido de popups de trabalho. Nenhum popup/modal é fechado automaticamente.
- Uma consulta cancelável em uma listagem raiz não bloqueia a restauração.

No Windows, Backup não chama `Leave` apenas por alternar para outra aba: a página continua na pilha de sua seção. A limpeza ocorre ao sair de fato da pilha ou substituir o Shell. O comportamento Android de `Leave` permanece igual.

## Ciclo de vida

O componente pertence a uma instância do AppShell. Loaded, HandlerChanged e Navigated permitem encontrar o NavigationView da TabBar diretamente pelo handler, evitando selecionar o flyout externo. Inscrições são idempotentes. Unloaded desinscreve eventos nativos, notificações da coleção e callbacks de template, restaura o layout original e invalida a coordenação.

Mudanças de template/tema usam eventos e um LayoutUpdated de uma única execução para aguardar materialização. Não há polling, timer recorrente, atraso artificial ou inscrição permanente em LayoutUpdated. Redimensionar a janela usa a medição/organização normal do WinUI. Nenhuma referência estática forte é mantida para instâncias de sessão.

## Arquivos

Criados:

- `Application/Interfaces/ITabReselectionAware.cs` (contratos de raiz e guarda).
- `Application/State/TabReselectionCoordinator.cs`.
- `Platforms/Windows/DesktopShellNavigation.cs`.
- `Tests/ACSView.BugRegressionTests/ListPlatform.cs`.
- `Tests/ACSView.BugRegressionTests/ShellNavigationRegressionTests.cs`.
- Este documento.

Modificados:

- `Views/AppShell.xaml.cs`.
- `Views/Registers.xaml.cs`, `Views/Desktop/DesktopRegisters.xaml.cs`, `ViewModels/RegistersViewModel.cs`.
- `Views/HousesPage.xaml.cs`, `ViewModels/HousesPageViewModel.cs`.
- `Views/OverallView.xaml.cs`.
- `Views/AllVisits.xaml.cs`, `ViewModels/AllVisitsViewModel.cs`.
- `Views/BackupPage.xaml.cs`, `Views/ImportDataPage.xaml.cs`, `Views/ImportHistoryPage.cs`, `Views/DataCleanupPage.xaml.cs`.
- `Views/AccountSecurityPage.cs`, `Views/AccountCredentialsView.cs` (somente exposição do estado busy).
- `Tests/ACSView.BugRegressionTests/ACSView.BugRegressionTests.csproj` e `Program.cs`.

Não foi necessário modificar AppShell.xaml, MauiProgram, DI, DesktopWindowAppearance nem BrandShellRenderer.

## Testes automatizados

`dotnet run --project Tests/ACSView.BugRegressionTests --no-restore`: **104 verificações passaram** (79 existentes e 25 novas). Os testes novos executam as ViewModels de produção e a coordenação, substituindo a infraestrutura MAUI por stubs. Cobrem:

- Rejeição de outra seção, cliques concorrentes, invalidação ao sair/voltar e liberação após erro.
- Limpeza dos filtros combinados, pesquisa, ordenação e ScrollToId de Pessoas.
- Paginação de 30 registros, retorno à primeira página e reaproveitamento do estado padrão.
- Snapshot coerente de filtro, consulta antiga e callback antigo já enfileirado.
- Cancelamento de debounce em Pessoas e Casas.
- Semântica preservada do botão convencional de Casas e restauração completa por resseleção.

Os testes de lógica não comprovam o comportamento do template nativo, teclado, cancelamento real de navegação, confirmações ou ciclo login/logout na interface.

## Compilações e validação funcional

Windows e Android são compilados sequencialmente. Para não sobrescrever os binários da janela aberta, a validação final Windows usa:

```powershell
dotnet build "ACS View.csproj" -f net10.0-windows10.0.19041.0 -p:TargetFrameworks=net10.0-windows10.0.19041.0 -p:OutputPath=tmp/shell-validation/windows/
dotnet build "ACS View.csproj" -f net10.0-android -p:TargetFrameworks=net10.0-android
```

- Windows final: passou, 0 erros, 311 avisos; log local `tmp-shell-windows-final.log`.
- Android final: passou, 0 erros, 50 avisos; log local `tmp-shell-android-final.log`.
- ACSView.Tests: passou (processo retornou 0); log local `tmp-shell-core-tests.log`.
- `git diff --check` global identifica espaços finais em alterações preexistentes de VetorialControl e VisitRecords. Esses arquivos não foram corrigidos incidentalmente. A checagem dos arquivos deste trabalho é executada separadamente.

A primeira compilação Windows foi aberta e o login foi realizado manualmente pelo usuário. Foi observada a barra com quatro abas à esquerda e Perfil no rodapé à direita na implementação experimental. Essa observação **não valida a estratégia final de layout**, que substituiu a experiência com rodapé para preservar as atualizações de aparência.

A automação foi interrompida por Escape. Depois da autorização para retomar, a ferramenta voltou a informar a interrupção por Escape. Não foram realizadas novas ações na janela após essa resposta. Portanto, permanecem **pendentes na implementação final** todos os cenários de interação: alinhamento em vários tamanhos/temas, seleção e teclado, gestantes/indicadores, pesquisa e rolagem, pilhas de Perfil/Backup/Histórico/Visitas, operações críticas e formulários, cancelamento, overflow, logout/login e ausência de duplicação de handlers. Não houve teste funcional Android em dispositivo.

O executável final Windows está em `tmp/shell-validation/windows/ACSView.exe`; a janela aberta durante a inspeção inicial pertence ao build experimental anterior.

A implementação está compilada e coberta pelos testes de lógica descritos, mas a aceitação da integração nativa depende de executar esses cenários no build final. Não considerar a compilação como substituta dessa validação.
