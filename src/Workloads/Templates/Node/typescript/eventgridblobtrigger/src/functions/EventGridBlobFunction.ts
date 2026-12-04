import { app, InvocationContext } from '@azure/functions';

app.storageBlob('EventGridBlobFunction', {
    path: 'PathValue/{name}',
    connection: 'ConnectionValue',
    source: 'EventGrid',
    handler: (blob: Buffer, context: InvocationContext): void => {
        context.log(`Processed blob (${blob.length} bytes).`);
    }
});
