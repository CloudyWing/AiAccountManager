using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 把額度排程與重置券自動使用服務接到 Host 的生命週期。
/// </summary>
public static class QuotaSchedulerHostedServices {
    /// <summary>
    /// 註冊四個背景服務。
    /// </summary>
    /// <param name="services">服務集合。</param>
    /// <returns>同一個服務集合。</returns>
    public static IServiceCollection AddQuotaSchedulerHostedServices(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IHostedService, CodexQuotaHostedService>();
        services.AddSingleton<IHostedService, ResetCreditAutoUseHostedService>();
        services.AddSingleton<IHostedService, ClaudeQuotaHostedService>();
        services.AddSingleton<IHostedService, AgyQuotaHostedService>();
        return services;
    }

    private sealed class CodexQuotaHostedService : IHostedService {
        private readonly CodexQuotaScheduler scheduler;

        public CodexQuotaHostedService(CodexQuotaScheduler scheduler) {
            ArgumentNullException.ThrowIfNull(scheduler);
            this.scheduler = scheduler;
        }

        public Task StartAsync(CancellationToken cancellationToken) => scheduler.StartAsync();

        public Task StopAsync(CancellationToken cancellationToken) => scheduler.StopAsync(cancellationToken);
    }

    private sealed class ResetCreditAutoUseHostedService : IHostedService {
        private readonly CodexResetCreditAutoUseService service;

        public ResetCreditAutoUseHostedService(CodexResetCreditAutoUseService service) {
            ArgumentNullException.ThrowIfNull(service);
            this.service = service;
        }

        public Task StartAsync(CancellationToken cancellationToken) => service.StartAsync();

        public Task StopAsync(CancellationToken cancellationToken) => service.StopAsync(cancellationToken);
    }

    private sealed class ClaudeQuotaHostedService : IHostedService {
        private readonly ClaudeQuotaScheduler scheduler;

        public ClaudeQuotaHostedService(ClaudeQuotaScheduler scheduler) {
            ArgumentNullException.ThrowIfNull(scheduler);
            this.scheduler = scheduler;
        }

        public Task StartAsync(CancellationToken cancellationToken) => scheduler.StartAsync();

        public Task StopAsync(CancellationToken cancellationToken) => scheduler.StopAsync(cancellationToken);
    }

    private sealed class AgyQuotaHostedService : IHostedService {
        private readonly AgyQuotaScheduler scheduler;

        public AgyQuotaHostedService(AgyQuotaScheduler scheduler) {
            ArgumentNullException.ThrowIfNull(scheduler);
            this.scheduler = scheduler;
        }

        public Task StartAsync(CancellationToken cancellationToken) => scheduler.StartAsync();

        public Task StopAsync(CancellationToken cancellationToken) => scheduler.StopAsync(cancellationToken);
    }
}
