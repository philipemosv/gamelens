# GameLens: o que os jogadores reclamam e elogiam

- Repositório: `gamelens`. Nome na tela: GameLens.
- Descrição do repositório: `AI-powered summary of what players praise and complain about in Steam reviews. .NET, Angular and AWS.`

Este arquivo é o ponto de partida do projeto. Leia inteiro antes de propor qualquer coisa.

## 1. Objetivo

A pessoa digita o nome de um jogo, vê sugestões enquanto digita e abre um relatório com os temas que os jogadores mais **reclamam** e **elogiam** nas avaliações da Steam.

É também um projeto de portfólio para entrevistas. Precisa ter demonstração online e mostrar IA, cloud, mensageria, concorrência e banco de dados com cuidado de desempenho.

## 2. Quem está desenvolvendo

- Philipe, desenvolvedor .NET sênior (C#, ASP.NET Core, Angular, EF Core, SQL Server).
- Sabe quase nada de cloud. Só fez deploy básico no Azure.
- Mensageria: já depurou fluxos de eventos e usou RabbitMQ em um projeto pessoal.

## 3. Como trabalhar comigo (vale em todas as etapas)

1. Uma etapa por vez. Não comece a próxima sem eu pedir.
2. **Antes de codar**, explique em português simples os conceitos novos da etapa: o que é, que problema resolve, por que escolhemos e qual seria a alternativa. Compare com o que eu já conheço (.NET, SQL Server, RabbitMQ).
3. Mostre o plano e espere eu aprovar.
4. Passos pequenos. Antes de cada comando que cria algo na AWS, diga o que ele cria, quanto pode custar e como apagar.
5. **Depois de codar**, me faça de 3 a 5 perguntas como um entrevistador faria e corrija minhas respostas.
6. Registre o que foi explicado em `docs/APRENDIZADO.md` e as decisões em `docs/DECISOES.md`, incluindo quando a IA errou e como foi corrigido.
7. Se não tiver certeza sobre um serviço, limite ou preço, consulte a documentação oficial. Não chute.
8. Nunca coloque chave ou senha no código nem no chat. Credenciais eu mesmo configuro.

## 4. Fluxo de desenvolvimento com IA

Issue → arquitetura → implementação → code review → registro da mudança → CI → deploy.

- `CLAUDE.md` curto na raiz: padrões, comandos de build e teste, e as regras da seção 3.
- Subagentes versionados em `.claude/agents/`:
  - `arquiteto` (model: opus, só leitura): avalia o desenho antes de implementar.
  - `revisor` (model: sonnet, só leitura): procura bugs, falhas de segurança, falta de testes e custo escondido.
- Todo trabalho em branch com Pull Request, mesmo eu sendo o único.
- Review automático no PR com Claude Code GitHub Actions (`/install-github-app`).
- A IA do produto tem avaliação própria: um conjunto de reviews rotuladas por mim para medir se os temas estão certos.

## 5. Telas

Visual limpo, fundo claro, uma cor de destaque (#2447D8), texto #111827 e #4B5563, fontes Space Grotesk nos títulos e Inter no texto.

1. **Busca:** título "O que os jogadores acham?", uma linha de explicação e um único campo de texto.
2. **Digitando:** sugestões aparecem abaixo do campo, com nome do jogo e total de avaliações.
3. **Relatório:** nome do jogo, total e percentual de positivas, duas colunas ("Reclamações" e "Elogios") com três temas cada, e um aviso quando o relatório ainda é parcial. Abaixo, um **gráfico do percentual de positivas ao longo do tempo**, por mês, para ver se o jogo lançou mal e melhorou.
4. Rodapé: "Dados públicos da Steam. Projeto sem vínculo com a Valve."

Jogos iniciais: Elden Ring, Hollow Knight, Sekiro, Hades, Dead Cells, Lies of P (cerca de 2,7 milhões de avaliações no total; começar só pelas em inglês).

## 6. API da Steam (testada em 22/12/2026)

`GET https://api.steampowered.com/IUserReviewsService/GetAppReviews/v1/?input_json=...`

- Parâmetros: `appid`, `languages` (lista; vazio = inglês), `purchase_type` (1 = todas), `filter` (0 úteis, 1 recentes, 2 atualizadas), `review_type` (0 todas, 1 positivas, 2 negativas), `num_per_page` (máximo 100), `cursor`, `date_range_start` e `date_range_end` (os dois juntos), `filter_offtopic_activity`.
- Resposta: `query_summary` (só na primeira página), `reviews`, `cursor`, `total_matching`.
- A chave é opcional neste endpoint. HTTP 429 = limite atingido. O limite exato não foi encontrado.
- Medido: 4.000 reviews recentes de Sekiro em 22 s em sequência. Dividindo por mês (6 partições em paralelo), 3.740 em 4,1 s, sem duplicatas.
- Qualidade: 43% das reviews têm menos de 30 caracteres; 28% têm 100 ou mais. Filtrar antes de gastar com IA.
- Termos: https://steamcommunity.com/dev/apiterms (100 mil chamadas por dia; ler antes de publicar).
- Gráfico no tempo: `https://store.steampowered.com/appreviewhistogram/{appid}` devolve positivas e negativas por mês em uma chamada (testado em 22/12/2026 com No Man's Sky, appid 275850: 125 meses). **Não é documentado** e pode mudar. Alternativa documentada, ainda não testada para isso: `GetAppReviews` com `date_range` e `total_matching`, duas chamadas por mês. Isolar atrás de uma interface.
- Guardar de cada review desde a etapa 1: id, data, idioma e horas jogadas.
- Lista de jogos: `IStoreService/GetAppList` exige chave gratuita.

## 7. Arquitetura alvo na AWS (desenhada, ainda não testada)

```
Navegador → CloudFront + S3 (site, sugestões e relatórios prontos)
         → API Gateway + Lambda (pede análise, mostra andamento)
              → SQS (pedidos) → Lambda planejador (divide por idioma e mês)
              → SQS + fila de erros → Lambda coletor (máx. 5 juntos) → API da Steam
              → S3 (dados brutos) → SQS → Lambda filtro + vetores (Bedrock, Titan Text Embeddings V2)
              → Aurora Serverless v2 (PostgreSQL + pgvector)
              → último pedaço concluído → Lambda resumo (Claude Haiku no Bedrock)
```

Decisões para segurar o custo: Lambdas fora de VPC (sem NAT Gateway), banco pela RDS Data API, banco pausa sem uso (leva uns 15 s para voltar), sem Redis. Infra em CDK com C#. CloudWatch para logs e métricas. Estimativa: US$ 5 a 7 por mês com poucas visitas.

Stack: .NET 10 (confirmar o suporte no Lambda), Angular, xUnit, GitHub Actions com acesso à AWS por OIDC (sem chave fixa).

## 8. Etapas

Cada etapa termina com algo que dá para demonstrar.

| # | Entrega | O que eu vou aprender |
|---|---|---|
| 0 | Repositório, solução .NET, testes, CI, `CLAUDE.md` e subagentes | Fluxo com IA |
| 1 | Coletor rodando na minha máquina para 1 jogo, em paralelo por mês, salvando JSON, mais a série mensal do gráfico | Concorrência, paginação por cursor, limite de chamadas, repetição com espera |
| 2 | Telas em Angular lendo arquivos JSON locais, com o gráfico no tempo | Separar dados prontos de processamento |
| 3 | Conta AWS com MFA e alerta de orçamento. Filtro, vetores e temas de 1 jogo, rodando local e chamando o Bedrock | Permissões (IAM), embeddings, LLM, avaliação |
| 4 | Site e relatório publicados (**primeira demo online**) | S3, CloudFront, CDK |
| 5 | Coleta por filas e Lambdas | SQS, fila de erros, idempotência, repetição, concorrência máxima |
| 6 | API, Aurora e pgvector | API Gateway, banco serverless, índices |
| 7 | Os seis jogos, painel de métricas, avaliação da IA no CI, README com o diagrama | Observabilidade, custo |

## 9. Fase futura (depois da etapa 7, não começar antes)

1. **Antes e depois da atualização:** quais temas subiram ou caíram, marcando as datas no gráfico.
2. **Perguntar às avaliações:** "roda bem no Steam Deck?", com trechos reais como prova (busca por vetores).
3. **Alertas:** seguir um jogo e ser avisado quando surgir uma reclamação nova.
4. **Comparar jogos** tema por tema.
