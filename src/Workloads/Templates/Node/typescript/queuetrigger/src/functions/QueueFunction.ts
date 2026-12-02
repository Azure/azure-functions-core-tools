import { app, InvocationContext } from '@azure/functions';

app.storageQueue('QueueFunction', {
    queueName: 'QueueNameValue',
    connection: 'ConnectionValue',
    handler: (queueItem: unknown, context: InvocationContext): void => {
        context.log('Processed queue item:', queueItem);
    }
});
