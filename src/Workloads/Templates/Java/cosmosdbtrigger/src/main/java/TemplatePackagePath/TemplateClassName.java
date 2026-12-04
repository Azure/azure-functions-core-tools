package com.function;

import com.microsoft.azure.functions.annotation.*;
import com.microsoft.azure.functions.*;

import java.util.ArrayList;

/**
 * Azure Functions with Cosmos DB trigger.
 */
public class TemplateClassName {
    /**
     * This function will be invoked when there are inserts or updates in the specified database and collection.
     */
    @FunctionName("TemplateFunctionName")
    public void run(
        @CosmosDBTrigger(
            name = "items",
            databaseName = "DatabaseNameValue",
            containerName = "ContainerNameValue",
            leaseContainerName="LeaseContainerNameValue",
            connection = "ConnectionValue",
            createLeaseContainerIfNotExists = CreateLeaseContainerIfNotExistsValue
        )
        Object inputItem,
        final ExecutionContext context
    ) {
        context.getLogger().info("Java Cosmos DB trigger function executed.");
        ArrayList<?> inputItems = (ArrayList<?>) inputItem;
        context.getLogger().info("Documents modified: " + inputItems.size());
    }
}
