import { app, InvocationContext } from '@azure/functions';

app.serviceBusQueue('ServiceBusQueueFunction', {
    connection: 'ConnectionValue',
    queueName: 'QueueNameValue',
    handler: (message: unknown, context: InvocationContext): void => {
        context.log('Processed Service Bus queue message:', message);
    }
});
