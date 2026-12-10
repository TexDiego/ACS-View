# Conciliação cadastral de pacientes

## Estado da implementação

Implementação **parcial**. O importador já produz evidências independentes da auditoria,
e existe um comparador de conjuntos por lote com testes automatizados. A conciliação
completa ainda não está disponível na interface e os critérios de aceitação da
funcionalidade completa ainda não foram atendidos.

## Evidências de identificação

`PatientImportService` reutiliza sua identificação atual por CNS principal/adicional e
identidade composta. Nenhum segundo mecanismo de reconhecimento foi introduzido.

`PatientImportResultDto` contém evidências transitórias:

- `IdentifiedPatientIds`: presença reconhecida antes de qualquer gravação para pacientes
  existentes; para pacientes novos, após a criação fornecer seu identificador.
- `AmbiguousPatientIds`: todos os candidatos de linhas conflitantes.
- `PatientIdsWithUpdateFailures`: pacientes reconhecidos cuja atualização foi interrompida.
- `InsufficientIdentityRowCount`: linhas sem identidade suficiente, inclusive nome vazio.
- `DataRowCount` e `PatientRowsReadCompletely`: evidência de integridade da leitura.

Essas propriedades usam `JsonIgnore`. Não acrescentam identificadores sem classificação
à estrutura dos relatórios por arquivo nem alteram o formato do backup. Linhas repetidas
e ignoradas continuam confirmando presença. Auditorias geradas apenas pela resolução
familiar não confirmam presença de pessoas na planilha. A contagem distinta apresentada
pelo `ImportDataViewModel` agora utiliza a evidência do importador.

## Comparação por lote

`PatientReconciliationComparison` recebe uma cópia dos identificadores anteriores ao
lote e acumula somente os resultados das planilhas de pacientes. O chamador deve capturar
essa base antes de qualquer alteração e fornecer os resultados de todos os arquivos.
O comparador ainda não está conectado ao fluxo de importação da interface.

A diferença usa HashSet e operações de conjuntos:

`anteriores - encontrados - candidatos ambíguos`.

Novos identificadores não integram a base anterior. Presença inequívoca em qualquer
arquivo prevalece sobre ambiguidade em outro arquivo; o relatório original continua
mantendo os candidatos da linha conflitante. Falhas posteriores de atualização não
apagam a presença.

A conclusão exige abrangência completa, arquivos processados, sessão válida, pelo menos
uma planilha não vazia, leitura completa e ausência de linhas com identidade insuficiente.
O token é verificado antes da comparação. Modalidade parcial e lotes sem pacientes
retornam comparação não realizada. Cancelamento, sessão inválida e problemas de leitura
retornam comparação inconclusiva. Nesses casos `MissingPatientIds` é **null**, nunca uma
lista vazia que possa ser confundida com confirmação de ausência de divergências.

A segurança da sessão ainda precisa ser implementada pelo futuro coordenador; o
comparador recebe essa informação como entrada e não consulta autenticação ou SQLite.
Ele não modifica pacientes nem introduz rollback.

## Persistência e interface ainda pendentes

Ainda precisam ser implementados e validados:

- Seleção parcial/completa (parcial inicialmente), coordenação e finalização segura do lote.
- Entidades normalizadas por perfil, associação dos relatórios por arquivo, migração
  aditiva, índices, integridade referencial e persistência transacional idempotente.
- Representação histórica mínima independente de alterações e exclusões posteriores.
- Sequências de ausências com fonte de verdade histórica; parciais, ambiguidades e lotes
  inconclusivos não devem alterar sequências.
- Telas XAML/MVVM de resultados, pesquisa e ordenação, integração ao histórico e popup
  existente, navegação da aba Perfil e estados de carregamento/erro.
- Inventário de backup, remapeamento dos novos identificadores, restauração de backups
  antigos e limpeza das novas estruturas por perfil.
- Testes de persistência da conciliação, recorrência, isolamento, troca de sessão e backup
  das novas entidades; validação visual em Windows e Android.

Não há novas entidades persistidas, migrações ou serviços registrados em DI nesta etapa.
A versão do aplicativo não foi alterada. Nenhuma operação automática de exclusão,
inativação, alteração clínica ou desvinculação foi acrescentada.

## Verificação desta etapa

Os testes usam somente dados sintéticos. A suíte `ACSView.ImportTests` cobre evidência
por identidade composta, CNS adicional, registro ignorado, duplicidade, falha antes e
depois da gravação, campos parcialmente inválidos, ambiguidade, conflito CNS/identidade
e vínculos familiares sem presença. O comparador cobre união de arquivos, exemplo de
800 anteriores/750 encontrados/50 ausentes, novos pacientes, presença prevalecendo sobre
ambiguidade, parcial, cancelamento, sessão inválida, arquivo interrompido, planilha vazia,
identidade insuficiente e comparação sem divergências.

Validações realizadas: 130 verificações de importação, 486 de migração/persistência,
106 de backup e 6 de ciclo de sessão passaram. Compilação Windows concluída com zero
erros e 311 avisos. Compilação Android também concluída com zero erros após restauração dos ativos do target. Essas verificações não comprovam a funcionalidade completa, que
continua pendente, nem comportamento visual ou uso em dispositivos.

## Arquivos desta etapa

Criados:

- `Application/DTOs/PatientReconciliationResultDto.cs`
- `UseCases/Services/PatientReconciliationComparison.cs`
- `Tests/ACSView.ImportTests/PatientReconciliationTests.cs`
- `docs/patient-reconciliation.md`

Modificados:

- `Application/DTOs/PatientImportResultDto.cs`
- `UseCases/Services/PatientImportService.cs`
- `ViewModels/ImportDataViewModel.cs`
- `Tests/ACSView.ImportTests/ACSView.ImportTests.csproj`
- `Tests/ACSView.ImportTests/Program.cs`

Nenhuma nova interface de serviço foi adicionada. O comparador é um componente sem I/O,
com custo linear no total de evidências e pacientes anteriores e sem consultas individuais
ao banco. Seus resultados não são persistidos nem exibidos como conciliação disponível.
