const { app } = require('@azure/functions');

app.cosmosDB('CosmosDBFunction', {
    connection: 'ConnectionValue',
    databaseName: 'DatabaseNameValue',
    containerName: 'ContainerNameValue',
    leaseContainerName: 'leases',
    createLeaseContainerIfNotExists: true,
    handler: (documents, context) => {
        context.log(`Processed ${documents.length} changed documents.`);
    }
});
