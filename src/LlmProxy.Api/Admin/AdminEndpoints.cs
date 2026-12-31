using LlmProxy.Api.Security;
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using LlmProxy.Application.Abstractions;
using LlmProxy.Application.Routing;
using LlmProxy.Domain.Audit;
using LlmProxy.Domain.Deployments;
using LlmProxy.Domain.Models;
using LlmProxy.Domain.Nodes;
using LlmProxy.Domain.Routing;
using LlmProxy.Domain.Security;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LlmProxy.Api.Admin;

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder endpoints, bool entraEnabled)
    {
        var group = endpoints.MapGroup("/api/admin");
        if (entraEnabled)
        {
            group.RequireAuthorization("AdminRead");
        }

        group.MapGet("/session", (HttpContext httpContext) => Results.Ok(new
        {
            canWrite = !entraEnabled || httpContext.User.IsInRole("LlmProxy.Admin"),
            roles = httpContext.User.Claims
                .Where(claim => claim.Type == ClaimTypes.Role || claim.Type == "roles")
                .Select(claim => claim.Value)
                .Distinct()
                .OrderBy(value => value)
                .ToArray()
        }));

        group.MapGet("/overview", async (GatewayDbContext dbContext, IRequestLoadTracker tracker, CancellationToken cancellationToken) =>
        {
            var nodes = await dbContext.Nodes.AsNoTracking().OrderBy(node => node.Name).ToListAsync(cancellationToken);
            var deployments = await dbContext.Deployments.AsNoTracking().ToListAsync(cancellationToken);
            var models = await dbContext.Models.AsNoTracking().ToListAsync(cancellationToken);
            var today = DateTimeOffset.UtcNow.Date;
            var requestsToday = await dbContext.RequestMetrics.CountAsync(metric => metric.StartedAtUtc >= today, cancellationToken);

            return Results.Ok(new
            {
                nodes = new
                {
                    total = nodes.Count,
                    healthy = nodes.Count(node => node.Status == NodeStatus.Healthy),
                    degraded = nodes.Count(node => node.Status == NodeStatus.Degraded),
                    unhealthy = nodes.Count(node => node.Status == NodeStatus.Unhealthy),
                    draining = nodes.Count(node => node.Status == NodeStatus.Draining)
                },
                models = models.Count(model => model.Enabled),
                deployments = deployments.Count(deployment => deployment.Enabled),
                activeRequests = deployments.Sum(deployment => tracker.GetActive(deployment.Id)),
                requestsToday
            });
        });

        group.MapGet("/routing", (RoutingStrategyState strategyState) => Results.Ok(new
        {
            strategy = strategyState.Current,
            supportedStrategies = Enum.GetValues<RoutingStrategy>()
        }));

        var updateRouting = group.MapPut("/routing", async (
            UpdateRoutingRequest request,
            GatewayDbContext dbContext,
            RoutingStrategyState strategyState,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var policy = await dbContext.RoutingPolicies.SingleAsync(
                item => item.Id == RoutingPolicy.SingletonId,
                cancellationToken);
            var previous = policy.Strategy;
            policy.SetStrategy(request.Strategy);
            AddAudit(dbContext, httpContext, "routing.update", "routing_policy", policy.Id.ToString(), new
            {
                previous,
                current = policy.Strategy
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            strategyState.Set(policy.Strategy);

            return Results.Ok(new
            {
                strategy = strategyState.Current,
                supportedStrategies = Enum.GetValues<RoutingStrategy>(),
                policy.UpdatedAtUtc
            });
        });

        group.MapGet("/nodes", async (GatewayDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var nodes = await dbContext.Nodes.AsNoTracking().OrderBy(node => node.Name).ToListAsync(cancellationToken);
            return Results.Ok(nodes.Select(ToNodeResponse));
        });

        var createNode = group.MapPost("/nodes", async (
            CreateNodeRequest request,
            GatewayDbContext dbContext,
            UpstreamCredentialProtector upstreamCredentialProtector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = new InferenceNode(request.Name, request.BaseAddress, request.Weight, request.MaxConcurrency);
            if (!string.IsNullOrWhiteSpace(request.UpstreamBearerToken))
            {
                if (!upstreamCredentialProtector.IsConfigured)
                {
                    return Results.Problem("Security:UpstreamCredentialEncryptionKey must be configured before storing an upstream credential.", statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                node.SetUpstreamBearerTokenCiphertext(upstreamCredentialProtector.Protect(request.UpstreamBearerToken));
            }
            dbContext.Nodes.Add(node);
            AddAudit(dbContext, httpContext, "node.create", "node", node.Id.ToString(), new
            {
                node.Name,
                node.BaseAddress,
                node.Weight,
                node.MaxConcurrency
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Created($"/api/admin/nodes/{node.Id}", ToNodeResponse(node));
        });

        var updateNode = group.MapPut("/nodes/{id:guid}", async (
            Guid id,
            UpdateNodeRequest request,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.FindAsync([id], cancellationToken);
            if (node is null) return Results.NotFound();
            if (ManagementKeyMiddleware.IsKeyRequest(httpContext) && !ManagementKeyMiddleware.SameAddress(node.BaseAddress, request.BaseAddress) &&
                (node.UpstreamBearerTokenCiphertext is not null ||
                 await dbContext.Deployments.AnyAsync(x => x.NodeId == id && x.UpstreamBearerTokenCiphertext != null, cancellationToken)))
                return ManagementKeyMiddleware.AddressChangeRefused();
            var before = new { node.Name, node.BaseAddress, node.Weight, node.MaxConcurrency };
            node.Update(request.Name, request.BaseAddress, request.Weight, request.MaxConcurrency);
            AddAudit(dbContext, httpContext, "node.update", "node", node.Id.ToString(), new
            {
                before,
                after = new { node.Name, node.BaseAddress, node.Weight, node.MaxConcurrency }
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Ok(ToNodeResponse(node));
        });

        var setUpstreamCredential = group.MapPut("/nodes/{id:guid}/upstream-credential", async (
            Guid id,
            SetNodeUpstreamCredentialRequest request,
            GatewayDbContext dbContext,
            UpstreamCredentialProtector upstreamCredentialProtector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.BearerToken)) return Results.BadRequest(new { error = "BearerToken is required." });
            if (!upstreamCredentialProtector.IsConfigured)
            {
                return Results.Problem("Security:UpstreamCredentialEncryptionKey must be configured before storing an upstream credential.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            var node = await dbContext.Nodes.FindAsync([id], cancellationToken);
            if (node is null) return Results.NotFound();
            node.SetUpstreamBearerTokenCiphertext(upstreamCredentialProtector.Protect(request.BearerToken));
            AddAudit(dbContext, httpContext, "node.upstream_credential.set", "node", node.Id.ToString(), new { node.Name, configured = true });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { node.Id, hasUpstreamCredential = true });
        });

        var clearUpstreamCredential = group.MapDelete("/nodes/{id:guid}/upstream-credential", async (
            Guid id,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.FindAsync([id], cancellationToken);
            if (node is null) return Results.NotFound();
            node.SetUpstreamBearerTokenCiphertext(null);
            AddAudit(dbContext, httpContext, "node.upstream_credential.clear", "node", node.Id.ToString(), new { node.Name, configured = false });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        var testNodeConnection = group.MapPost("/nodes/{id:guid}/test-connection", async (
            Guid id,
            GatewayDbContext dbContext,
            IHttpClientFactory httpClientFactory,
            UpstreamCredentialProtector upstreamCredentialProtector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (node is null) return Results.NotFound();

            // A physical Agent is independently reachable when all deployments
            // are stopped. Never probe a historic /runtime/18000 model root as
            // evidence that the hardware/Agent itself has failed.
            var enabled = await dbContext.Deployments.AsNoTracking()
                .Where(x => x.NodeId == id && x.Enabled).ToListAsync(cancellationToken);
            var agentOnly = enabled.Count == 0 &&
                !string.IsNullOrWhiteSpace(node.ManagementBaseAddress);
            var target = enabled
                .Where(x => !string.IsNullOrWhiteSpace(x.RuntimeBaseAddress))
                .OrderBy(x => x.Id).FirstOrDefault();
            var availableRoots = enabled
                .Where(x => !string.IsNullOrWhiteSpace(x.RuntimeBaseAddress))
                .OrderBy(x => x.Id).Select(x => x.RuntimeBaseAddress!).ToArray();
            var serviceRoot = InferenceEndpoint.NormalizeBaseAddress(
                agentOnly || availableRoots.Length > 0
                    ? ChooseNodeTestRoot(node, availableRoots)
                    : node.BaseAddress);
            var healthUrl = InferenceEndpoint.Combine(serviceRoot, "/health");
            var modelsUrl = InferenceEndpoint.Combine(serviceRoot, "/v1/models");
            var chatUrl = agentOnly ? null :
                InferenceEndpoint.Combine(serviceRoot, "/v1/chat/completions");
            var responsesUrl = agentOnly ? null :
                InferenceEndpoint.Combine(serviceRoot, "/v1/responses");
            var client = httpClientFactory.CreateClient("probe");
            var credential = agentOnly ? node.ManagementBearerTokenCiphertext :
                target?.UpstreamBearerTokenCiphertext ?? node.UpstreamBearerTokenCiphertext;

            var health = await ProbeAsync(client, healthUrl, credential,
                upstreamCredentialProtector, cancellationToken);
            var openAi = agentOnly
                ? new EndpointProbe(modelsUrl.ToString(), false, null, 0,
                    "Not tested: no enabled inference runtime. Agent health is checked independently.")
                : await ProbeAsync(client, modelsUrl, credential,
                    upstreamCredentialProtector, cancellationToken);
            var success = health.Success && (agentOnly || openAi.Success);

            AddAudit(dbContext, httpContext, "node.test_connection", "node", node.Id.ToString(), new
            {
                node.Name,
                serviceRoot,
                probeMode = agentOnly ? "agent" : "inference",
                success,
                health = new { health.Success, health.StatusCode, health.LatencyMilliseconds, health.Error },
                openAi = new { openAi.Success, openAi.StatusCode, openAi.LatencyMilliseconds, openAi.Error }
            });
            await dbContext.SaveChangesAsync(cancellationToken);

            return Results.Ok(new
            {
                nodeId = node.Id,
                nodeName = node.Name,
                serviceRoot,
                probeMode = agentOnly ? "agent" : "inference",
                healthUrl = healthUrl.ToString(),
                modelsUrl = agentOnly ? null : modelsUrl.ToString(),
                chatCompletionsUrl = chatUrl?.ToString(),
                responsesUrl = responsesUrl?.ToString(),
                success,
                health,
                openAi
            });
        });

        var drainNode = group.MapPost("/nodes/{id:guid}/drain", (Guid id) =>
            Results.Json(new
            {
                code = "legacy_drain_deprecated",
                message = "Use the coordinated maintenance drain endpoint. It establishes an admission block before persisting Draining state.",
                replacement = $"/api/admin/nodes/{id}/maintenance/drain"
            }, statusCode: StatusCodes.Status410Gone));

        var enableNode = group.MapPost("/nodes/{id:guid}/enable", async (
            Guid id,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.FindAsync([id], cancellationToken);
            if (node is null) return Results.NotFound();
            node.Enable();
            AddAudit(dbContext, httpContext, "node.enable", "node", node.Id.ToString(), new { node.Name });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        var disableNode = group.MapPost("/nodes/{id:guid}/disable", async (
            Guid id,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.FindAsync([id], cancellationToken);
            if (node is null) return Results.NotFound();
            node.Disable();
            AddAudit(dbContext, httpContext, "node.disable", "node", node.Id.ToString(), new { node.Name });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        var deleteNode = group.MapDelete("/nodes/{id:guid}", async (
            Guid id,
            GatewayDbContext dbContext,
            IRequestLoadTracker loadTracker,
            LlmProxy.Api.AgentConnectivity.AgentRelayHub relay,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.FindAsync([id], cancellationToken);
            if (node is null) return Results.NotFound();
            if (node.Enabled)
            {
                return Results.Conflict(new { error = "Disable the node before deleting it." });
            }

            if (loadTracker.GetNodeActive(id) > 0)
            {
                return Results.Conflict(new { error = "The node still has active requests. Wait for it to become idle before deleting it." });
            }

            var deployments = await dbContext.Deployments
                .Where(deployment => deployment.NodeId == id)
                .ToListAsync(cancellationToken);

            if (deployments.Any(deployment => deployment.ManagedInstallationId != null))
            {
                return Results.Conflict(new
                {
                    error = "This node still has managed model installations. Remove them from Model & Hardware before deleting the node."
                });
            }

            dbContext.Deployments.RemoveRange(deployments);
            dbContext.NodeEnrollments.RemoveRange(await dbContext.NodeEnrollments
                .Where(x => x.NodeId == id).ToListAsync(cancellationToken));
            dbContext.Nodes.Remove(node);
            AddAudit(dbContext, httpContext, "node.delete", "node", node.Id.ToString(), new
            {
                node.Name,
                deploymentCount = deployments.Count
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            relay.Disconnect(id);
            return Results.NoContent();
        });

        group.MapGet("/models", async (GatewayDbContext dbContext, CancellationToken cancellationToken) =>
            Results.Ok(await dbContext.Models.AsNoTracking().OrderBy(model => model.PublicName).ToListAsync(cancellationToken)));

        var createModel = group.MapPost("/models", async (
            CreateModelRequest request,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var model = new ModelDefinition(request.PublicName, request.ProviderModelName, request.SupportsStreaming, request.SupportsTools, request.Surface);
            dbContext.Models.Add(model);
            AddAudit(dbContext, httpContext, "model.create", "model", model.Id.ToString(), new
            {
                model.PublicName,
                model.ProviderModelName,
                model.SupportsStreaming,
                model.SupportsTools,
                model.Surface
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Created($"/api/admin/models/{model.Id}", model);
        });

        // Removes a published name that nothing serves (the dashboard offers it for names with no deployment at all).
        var unpublishModel = group.MapDelete("/models/{id:guid}", async (
            Guid id, GatewayDbContext dbContext, HttpContext httpContext, CancellationToken cancellationToken) =>
        {
            var caller = ManagedModelOperations.Caller.From(httpContext);
            return await ModelUnpublish.RunAsync(dbContext, id, caller.Actor, caller.SourceIp, cancellationToken) switch
            {
                ModelUnpublish.Outcome.Removed => Results.NoContent(),
                ModelUnpublish.Outcome.NotFound => Results.NotFound(),
                _ => Results.Conflict(new { error = "model_has_deployments",
                    message = "This name still has an installation or a deployment on a server. Uninstall it first, then unpublish the name." })
            };
        });
        if (entraEnabled) unpublishModel.RequireAuthorization("AdminWrite");

        // What clients may expect from a model (tools, vision, reasoning, streaming) and its limits. Declarations only:
        // they are published on /v1/models/details and never block or rewrite a request.
        var updateModelProperties = group.MapPut("/models/{id:guid}/properties", async (
            Guid id,
            ModelPropertiesRequest request,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var model = await dbContext.Models.FindAsync([id], cancellationToken);
            if (model is null) return Results.NotFound();
            try
            {
                model.UpdateCapabilities(request.SupportsStreaming, request.SupportsTools, request.SupportsVision,
                    request.SupportsReasoning, request.ContextWindowTokens, request.MaxOutputTokens);
            }
            catch (ArgumentOutOfRangeException error)
            {
                return Results.BadRequest(new { error = "invalid_model_properties", message = error.Message });
            }
            AddAudit(dbContext, httpContext, "model.properties", "model", model.Id.ToString(), request);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Ok(model);
        });

        group.MapGet("/deployments", async (GatewayDbContext dbContext, CancellationToken cancellationToken) =>
            Results.Ok(await dbContext.Deployments.AsNoTracking().ToListAsync(cancellationToken)));

        var createDeployment = group.MapPost("/deployments", async (
            CreateDeploymentRequest request,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var nodeExists = await dbContext.Nodes.AnyAsync(node => node.Id == request.NodeId, cancellationToken);
            var modelExists = await dbContext.Models.AnyAsync(model => model.Id == request.ModelId, cancellationToken);
            if (!nodeExists || !modelExists)
            {
                return Results.BadRequest(new { error = "NodeId and ModelId must reference existing entities." });
            }

            if (await dbContext.Deployments.AnyAsync(x =>
                    x.NodeId == request.NodeId && x.ModelId == request.ModelId && x.ManagedInstallationId == null,
                    cancellationToken))
                return Results.Conflict(new { error = "manual_deployment_already_exists" });

            if (ManagementKeyMiddleware.IsKeyRequest(httpContext) && !string.IsNullOrWhiteSpace(request.RuntimeBaseAddress) &&
                await dbContext.Nodes.AnyAsync(x => x.Id == request.NodeId && x.UpstreamBearerTokenCiphertext != null, cancellationToken))
            {
                var nodeAddress = await dbContext.Nodes.Where(x => x.Id == request.NodeId).Select(x => x.BaseAddress).SingleAsync(cancellationToken);
                if (!ManagementKeyMiddleware.SameHost(nodeAddress, request.RuntimeBaseAddress))
                    return ManagementKeyMiddleware.AddressChangeRefused();
            }

            var deployment = new ModelDeployment(request.NodeId, request.ModelId, request.Weight, request.MaxConcurrency);
            if (!string.IsNullOrWhiteSpace(request.RuntimeBaseAddress))
            {
                deployment.ConfigureRuntime(request.RuntimeBaseAddress);
            }
            dbContext.Deployments.Add(deployment);
            AddAudit(dbContext, httpContext, "deployment.create", "deployment", deployment.Id.ToString(), new
            {
                deployment.NodeId,
                deployment.ModelId,
                deployment.Weight,
                deployment.MaxConcurrency
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Created($"/api/admin/deployments/{deployment.Id}", deployment);
        });

        var updateDeployment = group.MapPut("/deployments/{id:guid}", async (
            Guid id,
            UpdateDeploymentRequest request,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var deployment = await dbContext.Deployments.FindAsync([id], cancellationToken);
            if (deployment is null) return Results.NotFound();
            var before = new { deployment.Weight, deployment.MaxConcurrency, deployment.Enabled };
            if (request.Enabled && !deployment.Enabled && deployment.ManagedInstallationId is not null)
                return Results.Conflict(new { error = "health_check_required", message = "Use Check health & activate for an Agent-managed runtime." });
            deployment.SetCapacity(request.Weight, request.MaxConcurrency);
            if (request.Enabled) deployment.Enable(); else deployment.Disable();
            AddAudit(dbContext, httpContext, "deployment.update", "deployment", deployment.Id.ToString(), new
            {
                before,
                after = new { deployment.Weight, deployment.MaxConcurrency, deployment.Enabled }
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Ok(deployment);
        });

        var setDeploymentUpstreamCredential = group.MapPut("/deployments/{id:guid}/upstream-credential", async (
            Guid id,
            SetNodeUpstreamCredentialRequest request,
            GatewayDbContext dbContext,
            UpstreamCredentialProtector upstreamCredentialProtector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.BearerToken)) return Results.BadRequest(new { error = "BearerToken is required." });
            if (!upstreamCredentialProtector.IsConfigured)
            {
                return Results.Problem("Security:UpstreamCredentialEncryptionKey must be configured before storing an upstream credential.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var deployment = await dbContext.Deployments.FindAsync([id], cancellationToken);
            if (deployment is null) return Results.NotFound();
            deployment.SetUpstreamBearerTokenCiphertext(upstreamCredentialProtector.Protect(request.BearerToken));
            AddAudit(dbContext, httpContext, "deployment.upstream_credential.set", "deployment", deployment.Id.ToString(), new { configured = true });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Ok(new { deployment.Id, hasUpstreamCredential = true });
        });

        var clearDeploymentUpstreamCredential = group.MapDelete("/deployments/{id:guid}/upstream-credential", async (
            Guid id,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var deployment = await dbContext.Deployments.FindAsync([id], cancellationToken);
            if (deployment is null) return Results.NotFound();
            deployment.SetUpstreamBearerTokenCiphertext(null);
            AddAudit(dbContext, httpContext, "deployment.upstream_credential.clear", "deployment", deployment.Id.ToString(), new { configured = false });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        var consolidateNode = group.MapPost("/nodes/{sourceId:guid}/consolidate-into/{targetId:guid}", async (
            Guid sourceId,
            Guid targetId,
            GatewayDbContext dbContext,
            INodeMaintenanceCoordinator maintenanceCoordinator,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (sourceId == targetId) return Results.BadRequest(new { error = "Source and target hardware must be different." });

            var source = await dbContext.Nodes.SingleOrDefaultAsync(node => node.Id == sourceId, cancellationToken);
            var target = await dbContext.Nodes.SingleOrDefaultAsync(node => node.Id == targetId, cancellationToken);
            if (source is null || target is null) return Results.NotFound();

            var deployments = await dbContext.Deployments
                .Where(deployment => deployment.NodeId == sourceId)
                .ToListAsync(cancellationToken);
            if (deployments.Any(deployment => deployment.ManagedInstallationId != null))
            {
                return Results.Conflict(new { error = "Agent-managed model installations cannot be consolidated. Remove/redeploy them through Infrastructure so the management agent remains authoritative." });
            }

            var sourceModelIds = deployments.Select(deployment => deployment.ModelId).ToArray();
            var duplicateModels = await dbContext.Deployments.AsNoTracking()
                .Where(deployment => deployment.NodeId == targetId && sourceModelIds.Contains(deployment.ModelId))
                .Select(deployment => deployment.ModelId)
                .ToListAsync(cancellationToken);
            if (duplicateModels.Count > 0)
            {
                return Results.Conflict(new { error = "The target hardware already has one or more of the source model deployments." });
            }

            if (source.Status != NodeStatus.Draining)
            {
                if (!source.Enabled)
                {
                    return Results.Conflict(new { error = "Re-enable the source runtime before consolidation so LlmProxy can establish a coordinated drain." });
                }

                if (!await maintenanceCoordinator.TryBeginDrainAsync(sourceId, cancellationToken))
                {
                    return Results.Json(new { error = "Could not establish the distributed admission block required for safe consolidation." }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                source.StartDrain();
                AddAudit(dbContext, httpContext, "node.consolidate.drain", "node", source.Id.ToString(), new { source.Name, target = target.Name });
                await dbContext.SaveChangesAsync(cancellationToken);
                await maintenanceCoordinator.TryConfirmDrainAsync(sourceId, cancellationToken);
            }

            var status = await maintenanceCoordinator.GetStatusAsync(sourceId, cancellationToken);
            if (!status.CoordinationAvailable || !status.AdmissionBlocked)
            {
                return Results.Json(new { error = "Safe consolidation cannot be proven while capacity coordination is unavailable." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            if (status.ActiveRequests != 0)
            {
                return Results.Json(new
                {
                    code = "source_still_draining",
                    message = "The source runtime is draining. Retry consolidation after active requests reach zero.",
                    activeRequests = status.ActiveRequests
                }, statusCode: StatusCodes.Status202Accepted);
            }

            foreach (var deployment in deployments)
            {
                if (deployment.MaxConcurrency is null)
                {
                    deployment.SetCapacity(deployment.Weight, source.MaxConcurrency);
                }
                if (deployment.UpstreamBearerTokenCiphertext is null && source.UpstreamBearerTokenCiphertext is not null)
                {
                    deployment.SetUpstreamBearerTokenCiphertext(source.UpstreamBearerTokenCiphertext);
                }
                deployment.MoveToNode(targetId, deployment.RuntimeBaseAddress ?? source.BaseAddress);
            }

            dbContext.Nodes.Remove(source);
            AddAudit(dbContext, httpContext, "node.consolidate", "node", source.Id.ToString(), new
            {
                source = source.Name,
                target = target.Name,
                movedDeploymentIds = deployments.Select(deployment => deployment.Id).ToArray(),
                preservedRuntimeRoot = source.BaseAddress,
                targetPhysicalMaxConcurrency = target.MaxConcurrency
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            var coordinationCleaned = await maintenanceCoordinator.TryResumeAsync(sourceId, CancellationToken.None);

            return Results.Ok(new
            {
                sourceNodeId = sourceId,
                targetNodeId = targetId,
                movedDeployments = deployments.Count,
                coordinationCleanupPending = !coordinationCleaned
            });
        });

        group.MapGet("/api-credentials", async (GatewayDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var rows = await dbContext.ApiCredentials.AsNoTracking().OrderByDescending(item => item.CreatedAtUtc).Select(item => new
            {
                item.Id,
                item.Name,
                item.KeyPrefix,
                item.Enabled,
                item.CreatedAtUtc,
                item.ExpiresAtUtc,
                item.LastUsedAtUtc,
                item.UsageGroupId,
                item.EnforceCallerGovernance,
                item.OwnerTenantId,
                item.OwnerObjectId,
                item.OwnerPrincipalName,
                kind = item.IsPersonal ? "personal" : "organization",
                secretAvailable = item.SecretCiphertext != null,
                item.AllowedOriginsText
            }).ToListAsync(cancellationToken);
            return Results.Ok(rows.Select(item => new
            {
                item.Id,
                item.Name,
                item.KeyPrefix,
                item.Enabled,
                item.CreatedAtUtc,
                item.ExpiresAtUtc,
                item.LastUsedAtUtc,
                item.UsageGroupId,
                item.EnforceCallerGovernance,
                item.OwnerTenantId,
                item.OwnerObjectId,
                item.OwnerPrincipalName,
                item.kind,
                item.secretAvailable,
                allowedOrigins = OriginPolicy.ParseStored(item.AllowedOriginsText)
            }));
        });

        var createCredential = group.MapPost("/api-credentials", async (
            CreateApiCredentialRequest request,
            GatewayDbContext dbContext,
            ApiKeyHasher hasher,
            SensitiveDataProtector sensitiveDataProtector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var secret = ApiKeyHasher.GenerateSecret("lp_org_");
            var credential = new ApiCredential(request.Name, ApiKeyHasher.GetPrefix(secret), hasher.Hash(secret), request.ExpiresAtUtc);
            try { credential.SetAllowedOrigins(request.AllowedOrigins); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = "invalid_origins", message = error.Message }); }
            credential.SetSecretCiphertext(
                sensitiveDataProtector.Protect(secret, $"api-credential:{credential.Id}"));
            dbContext.ApiCredentials.Add(credential);
            AddAudit(dbContext, httpContext, "credential.create", "api_credential", credential.Id.ToString(), new
            {
                credential.Name,
                credential.KeyPrefix,
                credential.ExpiresAtUtc,
                kind = "organization",
                credential.EnforceCallerGovernance,
                allowedOrigins = credential.AllowedOrigins
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.Ok(new
            {
                credential.Id,
                credential.Name,
                credential.KeyPrefix,
                credential.CreatedAtUtc,
                credential.ExpiresAtUtc,
                kind = "organization",
                credential.EnforceCallerGovernance,
                allowedOrigins = credential.AllowedOrigins,
                secretAvailable = true,
                secret
            });
        });

        var revokeCredential = group.MapPost("/api-credentials/{id:guid}/revoke", async (
            Guid id,
            GatewayDbContext dbContext,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var credential = await dbContext.ApiCredentials.FindAsync([id], cancellationToken);
            if (credential is null) return Results.NotFound();
            credential.Revoke();
            AddAudit(dbContext, httpContext, "credential.revoke", "api_credential", credential.Id.ToString(), new
            {
                credential.Name,
                credential.KeyPrefix
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        group.MapGet("/metrics", async (int? take, GatewayDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var size = Math.Clamp(take ?? 100, 1, 500);
            var rows = await dbContext.RequestMetrics.AsNoTracking()
                .OrderByDescending(metric => metric.StartedAtUtc)
                .Take(size)
                .ToListAsync(cancellationToken);
            return Results.Ok(rows);
        });

        group.MapGet("/metrics/query", async (
            int? page,
            int? pageSize,
            string? model,
            Guid? nodeId,
            Guid? apiCredentialId,
            string? status,
            GatewayDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            var currentPage = Math.Max(page ?? 1, 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 200);
            var query = dbContext.RequestMetrics.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(model))
            {
                query = query.Where(metric => metric.LogicalModel.Contains(model));
            }

            if (nodeId is Guid selectedNodeId)
            {
                query = query.Where(metric => metric.NodeId == selectedNodeId);
            }

            if (apiCredentialId is Guid selectedCredentialId)
            {
                query = query.Where(metric => metric.ApiCredentialId == selectedCredentialId);
            }

            if (string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(metric => metric.StatusCode >= 200 && metric.StatusCode < 400);
            }
            else if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(metric => metric.StatusCode >= 400);
            }

            var total = await query.CountAsync(cancellationToken);
            var items = await query
                .OrderByDescending(metric => metric.StartedAtUtc)
                .Skip((currentPage - 1) * size)
                .Take(size)
                .ToListAsync(cancellationToken);

            return Results.Ok(new
            {
                items,
                total,
                page = currentPage,
                pageSize = size
            });
        });

        group.MapGet("/audit", async (int? take, GatewayDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var size = Math.Clamp(take ?? 100, 1, 500);
            var rows = await dbContext.AuditEvents.AsNoTracking()
                .OrderByDescending(item => item.OccurredAtUtc)
                .Take(size)
                .ToListAsync(cancellationToken);
            return Results.Ok(rows);
        });

        if (entraEnabled)
        {
            foreach (var endpoint in new[]
            {
                updateRouting,
                createNode,
                updateNode,
                setUpstreamCredential,
                clearUpstreamCredential,
                testNodeConnection,
                drainNode,
                enableNode,
                disableNode,
                deleteNode,
                createModel,
                updateModelProperties,
                createDeployment,
                updateDeployment,
                setDeploymentUpstreamCredential,
                clearDeploymentUpstreamCredential,
                consolidateNode,
                createCredential,
                revokeCredential
            })
            {
                endpoint.RequireAuthorization("AdminWrite");
            }
        }

        return endpoints;
    }

    private static void AddAudit(
        GatewayDbContext dbContext,
        HttpContext httpContext,
        string action,
        string entityType,
        string entityId,
        object? details = null)
    {
        var actor = ResolveActor(httpContext);
        var sourceIp = httpContext.Connection.RemoteIpAddress?.ToString();
        var detailsJson = details is null ? null : JsonSerializer.Serialize(details);
        dbContext.AuditEvents.Add(new AuditEvent(actor, action, entityType, entityId, sourceIp, detailsJson));
    }

    private static string ResolveActor(HttpContext httpContext)
    {
        if (httpContext.User.Identity?.IsAuthenticated != true)
        {
            return "local-admin";
        }

        return httpContext.User.FindFirst("preferred_username")?.Value
            ?? httpContext.User.FindFirst(ClaimTypes.Email)?.Value
            ?? httpContext.User.Identity?.Name
            ?? httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? "authenticated-admin";
    }

    private static object ToNodeResponse(InferenceNode node) => new
    {
        node.Id, node.Name, node.BaseAddress, node.HardwareMetricsBaseAddress, node.ManagementBaseAddress,
        hasManagementCredential = !string.IsNullOrWhiteSpace(node.ManagementBearerTokenCiphertext),
        hasUpstreamCredential = !string.IsNullOrWhiteSpace(node.UpstreamBearerTokenCiphertext),
        node.Enabled, node.Status, node.Weight, node.MaxConcurrency,
        node.LastHealthCheckUtc, node.LastHealthyAtUtc, node.LastHealthLatencyMilliseconds,
        node.LastHealthError, node.ConsecutiveHealthSuccesses, node.ConsecutiveHealthFailures
    };

    // Pure decision helper used by the connection test: never select the
    // stale physical-node runtime root when all deployments are disabled.
    public static string ChooseNodeTestRoot(InferenceNode node,
        IReadOnlyList<string> enabledRuntimeRoots) =>
        enabledRuntimeRoots.Count > 0 ? enabledRuntimeRoots[0] :
        !string.IsNullOrWhiteSpace(node.ManagementBaseAddress)
            ? node.ManagementBaseAddress
            : node.BaseAddress;

    private static async Task<EndpointProbe> ProbeAsync(HttpClient client, Uri url, string? upstreamBearerTokenCiphertext, UpstreamCredentialProtector upstreamCredentialProtector, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            upstreamCredentialProtector.ApplyBearer(request, upstreamBearerTokenCiphertext);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return new EndpointProbe(
                url.ToString(),
                response.IsSuccessStatusCode,
                (int)response.StatusCode,
                stopwatch.ElapsedMilliseconds,
                response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".Trim());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new EndpointProbe(url.ToString(), false, null, stopwatch.ElapsedMilliseconds, "Probe timed out.");
        }
        catch (HttpRequestException exception)
        {
            return new EndpointProbe(url.ToString(), false, null, stopwatch.ElapsedMilliseconds, exception.Message);
        }
    }

    public sealed record CreateNodeRequest(string Name, string BaseAddress, int Weight = 1, int MaxConcurrency = 4, string? UpstreamBearerToken = null);
    public sealed record SetNodeUpstreamCredentialRequest(string BearerToken);
    public sealed record UpdateNodeRequest(string Name, string BaseAddress, int Weight = 1, int MaxConcurrency = 4);
    public sealed record UpdateRoutingRequest(RoutingStrategy Strategy);
    public sealed record CreateModelRequest(string PublicName, string ProviderModelName, bool SupportsStreaming = true, bool SupportsTools = true, ModelSurface Surface = ModelSurface.OpenAi);
    public sealed record ModelPropertiesRequest(bool SupportsStreaming, bool SupportsTools, bool SupportsVision, bool SupportsReasoning, int? ContextWindowTokens, int? MaxOutputTokens);
    public sealed record CreateDeploymentRequest(Guid NodeId, Guid ModelId, int Weight = 1, int? MaxConcurrency = null, string? RuntimeBaseAddress = null);
    public sealed record UpdateDeploymentRequest(int Weight = 1, int? MaxConcurrency = null, bool Enabled = true);
    public sealed record CreateApiCredentialRequest(string Name, DateTimeOffset? ExpiresAtUtc = null, IReadOnlyList<string>? AllowedOrigins = null);
    public sealed record EndpointProbe(string Url, bool Success, int? StatusCode, long LatencyMilliseconds, string? Error);
}
