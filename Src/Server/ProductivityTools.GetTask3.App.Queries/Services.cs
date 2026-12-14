using Microsoft.Extensions.DependencyInjection;
using ProductivityTools.DateTimeTools;
using ProductivityTools.GetTask3.Infrastructure;
using ProductivityTools.GetTask3.Infrastructure.Repositories;
using System;
using System.Collections.Generic;
using System.Text;

namespace ProductivityTools.GetTask3.App.Queries
{
    public static class Services
    {
        public static IServiceCollection ConfigureServicesQueries(this IServiceCollection services)
        {
            services.AddScoped<ITaskQueries, TaskQueries>();
            services.AddScoped<IDefinedTaskQueries, DefinedTaskQueries>();
            services.AddScoped<IDebugQueries, DebugQueries>();
            services.AddScoped<IDateTimePT, DateTimePT>();

            services.ConfigureInfrastructureServices();
            return services;
        }
    }
}
