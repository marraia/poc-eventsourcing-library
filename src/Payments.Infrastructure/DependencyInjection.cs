using Marraia.EventSourcing.DependencyInjection;
using Marraia.EventSourcing.MarraiaMySql;
using Marraia.EventSourcing.MySql;
using Marraia.EventSourcing.Relational;
using Marraia.EventSourcing.Relational.Schema;
using Marraia.MySql.Configurations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Abstractions;
using Payments.Application.Invoices;
using Payments.Application.Payments;
using Payments.Application.Orders;
using Payments.Domain.Orders;
using Payments.Domain.Payments.Events;
using Payments.Infrastructure.Invoices;
using Payments.Infrastructure.Legacy;
using Payments.Infrastructure.MySql;
using Payments.Infrastructure.Orders;
using Payments.Infrastructure.Payments;

namespace Payments.Infrastructure;

public static class DependencyInjection
{
    /// <param name="configureEventSourcing">Ajustes da camada de entrada (ex.: autor do evento a partir da requisição HTTP).</param>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration,
        Action<EventSourcingBuilder>? configureEventSourcing = null)
    {
        DapperSetup.Configure();
        var connectionString = configuration.GetConnectionString("Payments")
            ?? throw new InvalidOperationException("ConnectionStrings:Payments não configurada.");
        var legacy = configuration.GetSection("LegacyCapture");
        var eventStore = EventStoreSettings.From(configuration);
        services.AddSingleton(eventStore);

        // 1. Acesso a dados como nos sistemas existentes: Marraia.MySql (Dapper + Unit of Work).
        services.AddMySql(connectionString);
        services.AddScoped<IUnitOfWork, MarraiaUnitOfWork>();
        services.AddScoped<IPaymentsTable, PaymentsTable>();
        services.AddScoped<IInvoicesTable, InvoicesTable>();
        services.AddSingleton<LegacyProcessSimulator>(); // só para demonstração
        services.AddScoped<IOrdersReadModel, OrdersReadModel>();

        // 2. Histórico de eventos das tabelas payments e invoices (Marraia.EventSourcing, modo Histórico de eventos).
        services.AddEventSourcing(es =>
        {
            es.UseMarraiaMySql()                                            // mesma conexão e transação do IUnitOfWork
              .AddEventTypesFromAssemblyContaining<PaymentRegistered>()
              .ConfigureRelational(o => o.SchemaMode = SchemaMode.Auto)     // produção: Validate + script na GMUD
              .AddEventJournal<PaymentState, Guid>("payment", j =>
              {
                  j.Table("payments", t => t
                          .Key(x => x.PaymentId, "payment_id")
                          .Column(x => x.CustomerId, "customer_id")
                          .Column(x => x.Amount, "amount")
                          .Column(x => x.Currency, "currency")
                          .Column(x => x.PaymentDate, "payment_date")
                          .Column(x => x.Method, "method")
                          .Column(x => x.Description, "description"))
                   .PartitionBy(x => x.CustomerId);   // auditoria e excluídos por cliente

                  if (legacy.GetValue("Enabled", true))
                      j.DetectExternalChanges(TimeSpan.FromSeconds(legacy.GetValue("IntervalSeconds", 10)));
                  if (legacy.GetValue("AutoImportBaseline", true))
                      j.ImportBaselineOnStartup();
              })
              // Mais uma tabela no mesmo event store: um AddEventJournal por tabela, cada uma com o seu tipo de
              // estado e o seu nome (stream type). As tabelas es_* são as mesmas; a coluna stream_type separa.
              .AddEventJournal<InvoiceState, long>("invoice", j =>   // chave BIGINT AUTO_INCREMENT
              {
                  j.Table("invoices", t => t
                          .Key(x => x.InvoiceId, "invoice_id")
                          .Column(x => x.CustomerId, "customer_id")
                          .Column(x => x.Number, "number")
                          .Column(x => x.Total, "total")
                          .Column(x => x.DueDate, "due_date")
                          .Column(x => x.Status, "status"))
                   .PartitionBy(x => x.CustomerId);

                  if (legacy.GetValue("Enabled", true))
                      j.DetectExternalChanges(TimeSpan.FromSeconds(legacy.GetValue("IntervalSeconds", 10)));
                  if (legacy.GetValue("AutoImportBaseline", true))
                      j.ImportBaselineOnStartup();
              })
              // Pedidos: entidade NOVA, no modo Event Sourcing puro. Sem tabela de estado, sem RecordAsync, sem
              // reconciliação: os eventos são a fonte da verdade e só a biblioteca grava. A tabela orders_read é uma
              // projeção (lista por cliente), atualizada na mesma transação e reconstruível.
              .AddEventSourced<Order, Guid>("order", s => s
                  .PartitionBy(o => o.CustomerId)              // auditoria e excluídos por cliente
                  .Project<OrdersReadProjection>());
            // 3. Onde ficam os eventos: decisão de quem implementa, por configuração (EventStore:Mode).
            //    SameDatabase (padrão): es_events no mesmo banco de payments, na mesma transação.
            //    SeparateDatabase: es_events em outro banco; aqui ficam só o controle e a outbox (entrega em segundos).
            if (eventStore.IsSeparate)
                es.UseSeparateMySqlEventLog(eventStore.EventLogConnectionString!);

            configureEventSourcing?.Invoke(es);
        });

        return services;
    }
}
