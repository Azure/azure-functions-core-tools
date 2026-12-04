import { app, InvocationContext } from '@azure/functions';

app.cosmosDB('CosmosDBFunction', {
    connection: 'ConnectionValue',
    databaseName: 'DatabaseNameValue',
    containerName: 'ContainerNameValue',
    leaseContainerName: 'leases',
    createLeaseContainerIfNotExists: true,
    handler: (documents: unknown[], context: InvocationContext): void => {
        context.log(`Processed ${documents.length} changed documents.`);
    }
});
