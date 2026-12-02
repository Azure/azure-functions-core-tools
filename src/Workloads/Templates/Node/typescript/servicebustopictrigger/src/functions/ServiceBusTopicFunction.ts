import { app, InvocationContext } from '@azure/functions';

app.serviceBusTopic('ServiceBusTopicFunction', {
    connection: 'ConnectionValue',
    topicName: 'TopicNameValue',
    subscriptionName: 'SubscriptionNameValue',
    handler: (message: unknown, context: InvocationContext): void => {
        context.log('Processed Service Bus topic message:', message);
    }
});
