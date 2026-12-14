#region Using directives
using System;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;
using FTOptix.UI;
using FTOptix.HMIProject;
using FTOptix.NativeUI;
using FTOptix.OPCUAServer;
using FTOptix.CoreBase;
using FTOptix.NetLogic;
using FTOptix.Alarm;
using FTOptix.OPCUAClient;
using FTOptix.Core;
using FTOptix.EventLogger;
#endregion

public class ScalarToBitArrayConverterLogic : BaseNetLogic
{
    public override void Start()
    {
        var context = LogicObject.Context;
        logicObjectAffinityId = context.AssignAffinityId();
        logicObjectSenderId = context.AssignSenderId();
        arrayVariable = LogicObject.Owner.GetVariable("ArrayVariable");
        scalarVariable = LogicObject.Owner.GetVariable("ScalarVariable");

        VerifyVariables();

        variableSynchronizer = new RemoteVariableSynchronizer();
        variableSynchronizer.Add(new IUAVariable[] { scalarVariable });

        using (var resumeDispatchOnDispose = context.SuspendDispatch(logicObjectAffinityId))
        {
            arrayVariableValueChangeObserver = new CallbackVariableChangeObserver(ArrayVariableValueChanged);
            scalarVariableValueChangeObserver = new CallbackVariableChangeObserver(ScalarVariableValueChanged);

            arrayVariableRegistration = arrayVariable.RegisterEventObserver(
                arrayVariableValueChangeObserver, EventType.VariableValueChanged, logicObjectAffinityId);

            scalarVariableRegistration = scalarVariable.RegisterEventObserver(
                scalarVariableValueChangeObserver, EventType.VariableValueChanged, logicObjectAffinityId);

            ForeachBit(scalarVariable.Value.Value, SetBitInArrayVariable);
        }
    }

    public override void Stop()
    {
        using (var destroyDispatchOnDispose = LogicObject.Context.TerminateDispatchOnStop(logicObjectAffinityId))
        {
            if (variableSynchronizer != null)
            {
                variableSynchronizer.Dispose();
                variableSynchronizer = null;
            }

            if (scalarVariableRegistration != null)
            {
                scalarVariableRegistration.Dispose();
                scalarVariableRegistration = null;
            }

            if (arrayVariableRegistration != null)
            {
                arrayVariableRegistration.Dispose();
                arrayVariableRegistration = null;
            }

            scalarVariableValueChangeObserver = null;
            arrayVariableValueChangeObserver = null;
            scalarVariable = null;
            arrayVariable = null;
            logicObjectSenderId = 0;
            logicObjectAffinityId = 0;
        }
    }

    /// <summary>
    /// This method updates an array variable's value based on changes to its underlying scalar value.
    /// <example>
    /// For example:
    /// <code>
    /// var newValue = await arrayVariable.GetNextValueAsync();
    /// </code>
    /// where newValue represents the updated value after applying the changes.
    /// </example>
    /// </summary>
    /// <param name="variable">The array variable whose value is changing.</param>
    /// <param name="newValue">The new value for the array variable.</param>
    /// <param name="oldValue">The previous value of the array variable before changes.</param>
    /// <param name="indexes">An array containing indices that need to be set or cleared.</param>
    /// <param name="senderId">The sender ID used to identify this update operation.</param>
    private void ArrayVariableValueChanged(IUAVariable variable, UAValue newValue, UAValue oldValue, ElementAccess elementAccess, ulong senderId)
    {
        if (senderId == logicObjectSenderId)
            return;

        if (elementAccess.ArrayIndex != null && elementAccess.ArrayIndex.Length > 0)
        {
            using (var restorePreviousSenderIdOnDispose = LogicObject.Context.SetCurrentThreadSenderId(logicObjectSenderId))
            {
                var scalarValue = scalarVariable.Value.Value;
                SetBit(ref scalarValue, (int)elementAccess.ArrayIndex[0], (bool)newValue);
                scalarVariable.Value = new UAValue(scalarValue);
            }
        }
        else
            throw new NotImplementedException("Changes to the entire value of the ArrayVariable are not supported");
    }

    /// <summary>
    /// This method handles changes in scalar variables by restoring previous sender IDs on dispose.
    /// It processes bit changes between old and new values for an array variable associated with the specified logic object.
    /// </summary>
    /// <param name="variable">The variable whose value has changed.</param>
    /// <param name="newValue">The new value of the variable.</param>
    /// <param name="oldValue">The old value of the variable.</param>
    /// <param name="indexes">An array containing index positions where the change occurred.</param>
    /// <param name="senderId">The sender ID before the change.</param>
    private void ScalarVariableValueChanged(IUAVariable variable, UAValue newValue, UAValue oldValue, ElementAccess elementAccess, ulong senderId)
    {
        if (senderId == logicObjectSenderId)
            return;

        using (var restorePreviousSenderIdOnDispose = LogicObject.Context.SetCurrentThreadSenderId(logicObjectSenderId))
        {
            ForeachBitChanged(oldValue.Value, newValue.Value, SetBitInArrayVariable);
        }
    }

    /// <summary>
    /// Verifies that the variables are valid before proceeding with further operations.
    /// If any variable is missing, an ArgumentException is thrown.
    /// Checks for the existence of each variable and ensures it's a one-dimensional boolean array.
    /// Validates the data type compatibility between the array and scalar variables.
    /// Throws ArgumentExceptions if the conditions are not met.
    /// </summary>
    /// <remarks>
    /// The function checks whether the arrayVariable is a one-dimensional boolean array,
    /// ensuring its length matches the scalarVariable's length when both are integers.
    /// It also validates the data types of the scalarVariable and arrayVariable against specified criteria.
    /// </remarks>
    private void VerifyVariables()
    {
        if (arrayVariable == null)
            throw new ArgumentException("ArrayVariable not found");

        if (scalarVariable == null)
            throw new ArgumentException("ScalarVariable not found");

        if (arrayVariable.DataType != OpcUa.DataTypes.Boolean)
            throw new ArgumentException("ArrayVariable must be a one-dimensional boolean array");

        if (arrayVariable.ArrayDimensions.Length != 1)
            throw new ArgumentException("ArrayVariable must be a one-dimensional boolean array");

        var scalarDataTypeId = scalarVariable.DataType;
        var arrayLength = arrayVariable.ArrayDimensions[0];

        if (scalarDataTypeId == OpcUa.DataTypes.SByte || scalarDataTypeId == OpcUa.DataTypes.Byte)
        {
            if (arrayLength != 8)
                throw new ArgumentException("ArrayVariable and ScalarVariable have incompatible dimensions");
        }
        else if (scalarDataTypeId == OpcUa.DataTypes.Int16 || scalarDataTypeId == OpcUa.DataTypes.UInt16)
        {
            if (arrayLength != 16)
                throw new ArgumentException("ArrayVariable and ScalarVariable have incompatible dimensions");
        }
        else if (scalarDataTypeId == OpcUa.DataTypes.Int32 || scalarDataTypeId == OpcUa.DataTypes.UInt32)
        {
            if (arrayLength != 32)
                throw new ArgumentException("ArrayVariable and ScalarVariable have incompatible dimensions");
        }
        else if (scalarDataTypeId == OpcUa.DataTypes.Int64 || scalarDataTypeId == OpcUa.DataTypes.UInt64)
        {
            if (arrayLength != 64)
                throw new ArgumentException("ArrayVariable and ScalarVariable have incompatible dimensions");
        }
        else
            throw new ArgumentException("ScalarVariable must be a concrete subtype of Integer or UInteger");
    }

    /// <summary>
    /// This method iterates through each bit of the given object's size.
    /// If the type is a numeric type, it calls the provided action for each bit.
    /// Supports sbyte, short, int, long, byte, ushort, uint, and ulong types.
    /// Throws ArgumentException if the value argument is not an integer or uinteger.
    /// </summary>
    /// <param name="value">The object whose bits are to be iterated.</param>
    /// <param name="numberOfBits">The total number of bits in the object.</param>
    /// <param name="bitAction">The action to perform on each bit.</param>
    private void ForeachBit(object value, Action<int, bool> bitAction)
    {
        var numberOfBits = SizeOf(value);

        if (value is sbyte)
            ForeachBit((sbyte)value, numberOfBits, bitAction);
        else if (value is short)
            ForeachBit((short)value, numberOfBits, bitAction);
        else if (value is int)
            ForeachBit((int)value, numberOfBits, bitAction);
        else if (value is long)
            ForeachBit((long)value, numberOfBits, bitAction);
        else if (value is byte)
            ForeachBit((byte)value, numberOfBits, bitAction);
        else if (value is ushort)
            ForeachBit((ushort)value, numberOfBits, bitAction);
        else if (value is uint)
            ForeachBit((uint)value, numberOfBits, bitAction);
        else if (value is ulong)
            ForeachBit((long)(ulong)value, numberOfBits, bitAction);
        else
            throw new ArgumentException("Value argument must be an integer or uinteger");
    }

    /// <summary>
    /// This method iterates through each bit position in a given long integer.
    /// It uses an action delegate to process each bit individually.
    /// The provided action delegate receives the bit index and its corresponding boolean flag as parameters.
    /// </summary>
    /// <param name="number">The long integer to examine.</param>
    /// <param name="numberOfBits">The total number of bits to check.</param>
    /// <param name="bitAction">An action delegate that processes each bit.</param>
    private void ForeachBit(long number, int numberOfBits, Action<int, bool> bitAction)
    {
        for (int i = 0; i < numberOfBits; ++i)
        {
            var flag = GetBit(number, i);
            bitAction(i, flag);
        }
    }

    /// <summary>
    /// This method processes changes to bits within an object's value.
    /// <example>
    /// For example:
    /// <code>
    /// object oldObject = new object(); // Assume some initial object with bits changed.
    /// ForeachBitChanged(oldObject, new Object(), numberOfBits => { /* Process change */ });
    /// </code>
    /// The method will process each bit individually based on the type of the old and new objects.
    /// If both are sbyte, it calls itself recursively for each bit; otherwise, it calls the provided action for each bit.
    /// </example>
    /// </summary>
    /// <param name="oldValue">The previous object state before the change.</param>
    /// <param name="newValue">The current object state after the change.</param>
    /// <param name="onBitChangedAction">A delegate that gets called when a bit is changed.</param>
    /// <remarks>
    /// - The method assumes that both 'oldValue' and 'newValue' are integers or unsigned integers.
    /// - It handles different types of integer sizes by calling appropriate recursive functions.
    /// - If either 'oldValue' or 'newValue' is not an integer or unsigned integer, an ArgumentException is thrown.
    /// </remarks>
    private void ForeachBitChanged(object oldValue, object newValue, Action<int, bool> onBitChangedAction)
    {
        var numberOfBits = SizeOf(oldValue);

        if (oldValue is sbyte)
            ForeachBitChanged((sbyte)oldValue, (sbyte)newValue, numberOfBits, onBitChangedAction);
        else if (oldValue is short)
            ForeachBitChanged((short)oldValue, (short)newValue, numberOfBits, onBitChangedAction);
        else if (oldValue is int)
            ForeachBitChanged((int)oldValue, (int)newValue, numberOfBits, onBitChangedAction);
        else if (oldValue is long)
            ForeachBitChanged((long)oldValue, (long)newValue, numberOfBits, onBitChangedAction);
        else if (oldValue is byte)
            ForeachBitChanged((byte)oldValue, (byte)newValue, numberOfBits, onBitChangedAction);
        else if (oldValue is ushort)
            ForeachBitChanged((ushort)oldValue, (ushort)newValue, numberOfBits, onBitChangedAction);
        else if (oldValue is uint)
            ForeachBitChanged((uint)oldValue, (uint)newValue, numberOfBits, onBitChangedAction);
        else if (oldValue is ulong)
            ForeachBitChanged((long)(ulong)oldValue, (long)(ulong)newValue, numberOfBits, onBitChangedAction);
        else
            throw new ArgumentException("OldValue and NewValue arguments must be an integer or uinteger");
    }

    /// <summary>
    /// This method iterates through each bit position within the specified range of bits.
    /// It compares the corresponding bits from the `oldNumber` and `newNumber`.
    /// If the flags differ at any bit position, it triggers the provided action with the index and the new flag value.
    /// </summary>
    /// <param name="oldNumber">The original number whose bits are compared.</param>
    /// <param name="newNumber">The current number where bits are checked against `oldNumber`.</param>
    /// <param name="numberOfBits">The total number of bits to process.</param>
    /// <param name="onBitChangedAction">An action that will be executed when a bit changes.</param>
    private void ForeachBitChanged(long oldNumber, long newNumber, int numberOfBits, Action<int, bool> onBitChangedAction)
    {
        for (int i = 0; i < numberOfBits; ++i)
        {
            var oldFlag = GetBit(oldNumber, i);
            var newFlag = GetBit(newNumber, i);
            if (oldFlag != newFlag)
                onBitChangedAction(i, newFlag);
        }
    }

    /// <summary>
    /// This method sets a bit at a specified index for a given value.
    /// It supports setting bits for different data types including sbyte, short, int, long, byte, ushort, uint, and ulong.
    /// If the value is not one of these supported types, it throws an ArgumentException.
    /// The method works by casting the value to its underlying type before calling the SetBit method and then back to the original type after modification.
    /// </summary>
    /// <param name="value">The value whose bit will be set.</param>
    /// <param name="index">The position of the bit to set.</param>
    /// <param name="flag">The flag indicating whether to set the bit.</param>
    private void SetBit(ref object value, int index, bool flag)
    {
        if (value is sbyte)
        {
            var number = (long)(sbyte)value;
            SetBit(ref number, index, flag);
            value = (sbyte)number;
        }
        else if (value is short)
        {
            var number = (long)(short)value;
            SetBit(ref number, index, flag);
            value = (short)number;
        }
        else if (value is int)
        {
            var number = (long)(int)value;
            SetBit(ref number, index, flag);
            value = (int)number;
        }
        else if (value is long)
        {
            var number = (long)value;
            SetBit(ref number, index, flag);
            value = number;
        }
        else if (value is byte)
        {
            var number = (long)(byte)value;
            SetBit(ref number, index, flag);
            value = (byte)number;
        }
        else if (value is ushort)
        {
            var number = (long)(ushort)value;
            SetBit(ref number, index, flag);
            value = (ushort)number;
        }
        else if (value is uint)
        {
            var number = (long)(uint)value;
            SetBit(ref number, index, flag);
            value = (uint)number;
        }
        else if (value is ulong)
        {
            var number = (long)(ulong)value;
            SetBit(ref number, index, flag);
            value = (ulong)number;
        }
        else
            throw new ArgumentException("Value argument must be an integer or uinteger");
    }

    /// <summary>
    /// This method determines the size of the given object in bytes.
    /// <example>
    /// For example:
    /// <code>
    /// int size = SizeOf(new byte[1]);
    /// </code>
    /// results in <c>size</c>'s having the value 1.
    /// </example>
    /// </summary>
    /// <param name="value">The object whose size is to be determined.</param>
    /// <returns>
    /// The size of the input object in bytes.
    /// </returns>
    private int SizeOf(object value)
    {
        if (value is sbyte || value is byte)
            return 8;
        if (value is short || value is ushort)
            return 16;
        if (value is int || value is uint)
            return 32;
        if (value is long || value is ulong)
            return 64;

        throw new ArgumentException("Value argument must be an integer or uinteger");
    }

    /// <summary>
    /// This method checks if the specified bit at the given index is set in the long number.
    /// <example>
    /// For example:
    /// <code>
    /// bool result = GetBit(4L, 2);
    /// </code>
    /// would result in <c>result</c> being true since the third bit from the right is set in the binary representation of 4.
    /// </example>
    /// </summary>
    /// <param name="number">The long number to check.</param>
    /// <param name="index">The index of the bit to check.</param>
    /// <returns>
    /// A boolean indicating whether the specified bit is set or not.
    /// </returns>
    /// <remarks>
    /// The index is zero-based; for example, the first bit is index 0.
    /// </remarks>
    private bool GetBit(long number, int index)
    {
        return (number & (1 << index)) != 0;
    }

    /// <summary>
    /// Sets a bit at a specific index in the given long number based on the flag value.
    /// If the flag is true, the specified bit will be set; otherwise, it will be cleared.
    /// The operation uses bitwise operations for efficiency.
    /// </summary>
    /// <param name="number">The long number whose bits are to be manipulated.</param>
    /// <param name="index">The index of the bit to set or clear.</param>
    /// <param name="flag">A boolean indicating whether to set or clear the bit.</param>
    private void SetBit(ref long number, int index, bool flag)
    {
        if (flag)
            number |= (1L << index);
        else
            number &= (~(1L << index));
    }

    /// <summary>
    /// This method sets the bit at the specified index in an array variable.
    /// <example>
    /// For example:
    /// <code>
    /// SetBitInArrayVariable(3, true);
    /// </code>
    /// will set the fourth element of the array variable to have the bit at index 3 set to true.
    /// </example>
    /// </summary>
    /// <param name="index">The index of the bit to be set.</param>
    /// <param name="flag">The boolean value indicating whether the bit should be set or cleared.</param>
    private void SetBitInArrayVariable(int index, bool flag)
    {
        arrayVariable.SetValue(flag, new uint[] { (uint)index });
    }

    uint logicObjectAffinityId;
    ulong logicObjectSenderId;

    IUAVariable arrayVariable;
    IUAVariable scalarVariable;

    IEventObserver arrayVariableValueChangeObserver;
    IEventObserver scalarVariableValueChangeObserver;
    IEventRegistration arrayVariableRegistration;
    IEventRegistration scalarVariableRegistration;

    RemoteVariableSynchronizer variableSynchronizer;
}
