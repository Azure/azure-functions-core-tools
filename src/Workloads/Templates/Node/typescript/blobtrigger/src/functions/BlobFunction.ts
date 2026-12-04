import { app, InvocationContext } from '@azure/functions';

app.storageBlob('BlobFunction', {
    path: 'PathValue/{name}',
    connection: 'ConnectionValue',
    handler: (blob: Buffer, context: InvocationContext): void => {
        context.log(`Processed blob (${blob.length} bytes).`);
    }
});
